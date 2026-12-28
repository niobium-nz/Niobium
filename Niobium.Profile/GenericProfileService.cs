using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text;

namespace Niobium.Profile
{
    public abstract class GenericProfileService<T> : IProfileService<T>, IAuthoritativeProfileService<T> where T : class, IProfile
    {
        private readonly IHttpClientFactory httpClientFactory;
        private readonly IOptions<ProfileOptions> options;
        private readonly ILogger<GenericProfileService<T>> logger;
        private readonly AuthoritativeProfileTransport? authoritativeTransport;
        private T? profile;

        // Preserve the existing constructor for legacy subclasses and compiled consumers.
        protected GenericProfileService(IHttpClientFactory httpClientFactory, IOptions<ProfileOptions> options,
            ILogger<GenericProfileService<T>> logger) : this(httpClientFactory, options, logger, null)
        { }

        protected GenericProfileService(IHttpClientFactory httpClientFactory, IOptions<ProfileOptions> options,
            ILogger<GenericProfileService<T>> logger, AuthoritativeProfileTransport? authoritativeTransport)
        {
            this.httpClientFactory = httpClientFactory;
            this.options = options;
            this.logger = logger;
            this.authoritativeTransport = authoritativeTransport;
        }

        public virtual string ProfileEndpoint => options.Value.ProfileServiceEndpoint;

        protected IOptions<ProfileOptions> Options { get => options; }

        public async Task<T?> RetrieveAsync(Guid tenant, Guid user, bool forceRefresh = false, CancellationToken? cancellationToken = null)
        {
            cancellationToken ??= CancellationToken.None;

            if (!forceRefresh && profile != null)
            {
                return profile;
            }

            HttpClient? httpClient = await GetHttpClientAsync(cancellationToken.Value);
            if (httpClient == null)
                return null;

            try
            {
                // Only an actual received GET response establishes HTTP absence. Keep the
                // existing whole-read timeout and configured content limit for successful JSON.
                using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken.Value);
                if (httpClient.Timeout != Timeout.InfiniteTimeSpan)
                    deadline.CancelAfter(httpClient.Timeout);
                using HttpResponseMessage response = await httpClient.GetAsync($"{ProfileEndpoint}/{tenant}/{user}",
                    HttpCompletionOption.ResponseHeadersRead, cancellationToken.Value);
                if (response.StatusCode == HttpStatusCode.NotFound)
                    return null;
                response.EnsureSuccessStatusCode();
                // Preserve ordinary Web deserialization, but never let its case-insensitive
                // binding silently choose between duplicate logical durable fields.
                JsonElement body = await ReadOrdinaryJsonAsync(response.Content,
                    httpClient.MaxResponseContentBufferSize, deadline.Token);
                if (body.ValueKind == JsonValueKind.Null)
                    return null;
                if (!HasUniqueProfileFields(body))
                    throw new JsonException();
                return body.Deserialize<T>(authoritativeJson);
            }
            catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.Value.IsCancellationRequested)
            {
                // The Profile body or native exception may contain private business values.
                logger.LogWarning("The Profile response could not be read.");
                throw new ApplicationException(InternalError.InternalServerError, "Error retrieving profile.");
            }
        }

        public async Task MergeAsync(Guid tenant, Guid user, T profile, CancellationToken? cancellationToken = null)
        {
            cancellationToken ??= CancellationToken.None;

            HttpClient? httpClient = await GetHttpClientAsync(cancellationToken.Value);
            if (httpClient == null)
                return;

            string json;
            try
            {
                json = JsonMarshaller.Marshall(profile);
                using JsonDocument payload = JsonDocument.Parse(json);
                if (!HasUniqueProfileFields(payload.RootElement))
                    throw new JsonException();
            }
            catch (Exception error) when (error is JsonException or NotSupportedException or InvalidOperationException)
            {
                throw new ApplicationException(InternalError.BadRequest, "Invalid Profile merge payload.");
            }
            using StringContent content = new(json, Encoding.UTF8, "application/json");
            try
            {
                using HttpResponseMessage response = await httpClient.PutAsync($"{ProfileEndpoint}/{tenant}/{user}", content, cancellationToken: cancellationToken.Value);
                if (!response.IsSuccessStatusCode)
                {
                    int status = (int)response.StatusCode;
                    // Never turn an unsuccessful upstream merge into a public redirect,
                    // informational response, or unrecognized protocol status.
                    throw new ApplicationException(status is >= 400 and <= 599 ? status : InternalError.BadGateway,
                        "The Profile merge was not accepted.");
                }
            }
            catch (Exception error) when (error is HttpRequestException or IOException
                || error is OperationCanceledException && !cancellationToken.Value.IsCancellationRequested)
            {
                logger.LogWarning("The Profile merge response could not be received.");
                throw new ApplicationException(InternalError.InternalServerError, "Error merging profile.");
            }
            finally
            {
                // Even an unavailable or conflicting response is not proof that a prior cached
                // representation remains current. Do not silently reissue the mutation here.
                this.profile = default;
            }
        }

        private const int MaximumProfileBytes = 1024 * 1024;
        private static readonly JsonSerializerOptions authoritativeJson = new(JsonSerializerDefaults.Web);

        // GetFromJsonAsync previously checked the declared content length and the
        // actual JSON stream after charset transcoding. Keep both limits now that
        // the received HTTP status must be observed before reading the body.
        private static async Task<JsonElement> ReadOrdinaryJsonAsync(HttpContent content, long limit,
            CancellationToken cancellationToken)
        {
            if (content.Headers.ContentLength is long length && length > limit)
                throw new HttpRequestException("The Profile response exceeds the configured size limit.");
            string? charset = content.Headers.ContentType?.CharSet;
            Encoding? encoding = charset == null ? null : Encoding.GetEncoding(
                charset.Length > 2 && charset[0] == '"' && charset[^1] == '"' ? charset[1..^1] : charset);
            using Stream input = await content.ReadAsStreamAsync(cancellationToken);
            using Stream? transcoded = encoding != null && encoding.CodePage != Encoding.UTF8.CodePage
                ? Encoding.CreateTranscodingStream(input, encoding, Encoding.UTF8, leaveOpen: true) : null;
            using ProfileReadLimitStream bounded = new(transcoded ?? input, limit);
            return await JsonSerializer.DeserializeAsync<JsonElement>(bounded, JsonSerializerOptions.Web, cancellationToken);
        }

        // Stream successful JSON without allocating a second full response buffer.
        // Read at most one byte past the remaining allowance to distinguish exact
        // limit EOF from over-limit content, even when length is unknown or buffered.
        private sealed class ProfileReadLimitStream(Stream input, long remaining) : Stream
        {
            private int Allowance(int count) => (int)Math.Min(count, remaining + 1);
            private int Record(int count)
            {
                if (count > remaining)
                    throw new HttpRequestException("The Profile response exceeds the configured size limit.");
                remaining -= count;
                return count;
            }
            public override bool CanRead => input.CanRead;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
            public override int Read(Span<byte> buffer) => Record(input.Read(buffer[..Allowance(buffer.Length)]));
            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
                => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
                => Record(await input.ReadAsync(buffer[..Allowance(buffer.Length)], cancellationToken));
            public override void Flush() => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        public async Task<ProfileReadResult<T>> ReadAuthoritativeAsync(Guid tenant, Guid user,
            CancellationToken cancellationToken = default)
        {
            if (tenant == Guid.Empty || user == Guid.Empty)
                return new(ProfileOutcome.Rejected);
            if (authoritativeTransport?.IsAvailable != true)
                return new(ProfileOutcome.Unavailable);
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(AuthoritativeProfileTransport.MaximumDuration);
            try
            {
                string endpoint = ProfileEndpoint;
                using HttpClient? client = await GetAuthoritativeClientAsync(endpoint, deadline);
                if (client == null)
                    return new(ProfileOutcome.AccessDenied);
                using HttpRequestMessage request = Request(HttpMethod.Get, endpoint, tenant, user);
                using HttpResponseMessage result = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                // Received GET status has its own public contract. The freshness and
                // representation checks remain required for a successful Profile only.
                if (result.StatusCode == HttpStatusCode.NotFound)
                    return new(ProfileOutcome.Missing);
                if (result.StatusCode == HttpStatusCode.Conflict)
                    return new(ProfileOutcome.Conflict);
                if (result.StatusCode == HttpStatusCode.OK && !IsFresh(result))
                    return new(ProfileOutcome.Unavailable);
                if (result.StatusCode != HttpStatusCode.OK)
                    return new(ReadFailure(result.StatusCode));
                byte[]? body = await ReadBoundedJsonAsync(result.Content, deadline.Token);
                if (body == null)
                    return new(ProfileOutcome.InvalidResponse);
                using JsonDocument document = JsonDocument.Parse(body);
                if (!HasUniqueProfileFields(document.RootElement)
                    || !MatchesIdentity(document.RootElement, "partitionKey", tenant)
                    || !MatchesIdentity(document.RootElement, "rowKey", user))
                    return new(ProfileOutcome.InvalidResponse);
                T? profile = document.RootElement.Deserialize<T>(authoritativeJson);
                return profile != null && profile.PartitionKey == tenant && profile.RowKey == user
                    ? new(ProfileOutcome.Found, profile) : new(ProfileOutcome.InvalidResponse);
            }
            catch (JsonException)
            {
                return new(ProfileOutcome.InvalidResponse);
            }
            catch (ApplicationException error) when (error.ErrorCode is InternalError.AuthenticationRequired or InternalError.Forbidden)
            {
                return new(ProfileOutcome.AccessDenied);
            }
            catch (Exception error) when (IsDependencyFailure(error, cancellationToken))
            {
                return new(ProfileOutcome.Unavailable);
            }
        }

        public Task<ProfileOutcome> CreateIfAbsentAsync<TRegistration>(Guid tenant, Guid user,
            TRegistration registration, CancellationToken cancellationToken = default) where TRegistration : class
            => CreateIfAbsentAsync(tenant, user, registration, ProfileRegistrationFieldNames.CamelCase, cancellationToken);

        public async Task<ProfileOutcome> CreateIfAbsentAsync<TRegistration>(Guid tenant, Guid user,
            TRegistration registration, ProfileRegistrationFieldNames fieldNames, CancellationToken cancellationToken) where TRegistration : class
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (tenant == Guid.Empty || user == Guid.Empty || registration == null
                || registration is IProfile profile && (profile.PartitionKey != tenant || profile.RowKey != user)
                || !Enum.IsDefined(fieldNames))
                return ProfileOutcome.Rejected;
            if (authoritativeTransport?.IsAvailable != true)
                return ProfileOutcome.Unavailable;
            // Validate the exact bytes before selecting a credential. The explicit enum is a
            // constrained durable schema decision, not a caller-provided serializer/transport.
            byte[] body;
            try
            {
                JsonSerializerOptions json = fieldNames == ProfileRegistrationFieldNames.DeclaredMemberNames
                    ? JsonSerializerOptions.Default : authoritativeJson;
                body = JsonSerializer.SerializeToUtf8Bytes(registration, json);
                if (body.Length > MaximumProfileBytes)
                    return ProfileOutcome.Rejected;
                using JsonDocument payload = JsonDocument.Parse(body);
                if (!HasUniqueProfileFields(payload.RootElement)
                    || !MatchesIdentity(payload.RootElement, "partitionKey", tenant, required: false)
                    || !MatchesIdentity(payload.RootElement, "rowKey", user, required: false))
                    return ProfileOutcome.Rejected;
            }
            catch (Exception error) when (error is JsonException or NotSupportedException or InvalidOperationException)
            {
                return ProfileOutcome.Rejected;
            }

            cancellationToken.ThrowIfCancellationRequested();
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(AuthoritativeProfileTransport.MaximumDuration);
            bool submitted = false;
            try
            {
                string endpoint = ProfileEndpoint;
                using HttpClient? client = await GetAuthoritativeClientAsync(endpoint, deadline);
                if (client == null)
                    return ProfileOutcome.AccessDenied;
                using HttpRequestMessage request = Request(HttpMethod.Put, endpoint, tenant, user);
                request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                deadline.Token.ThrowIfCancellationRequested();
                submitted = true;
                using HttpResponseMessage result = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                return result.StatusCode switch
                {
                    HttpStatusCode.Created => ProfileOutcome.Created,
                    HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict => ProfileOutcome.Conflict,
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => ProfileOutcome.AccessDenied,
                    HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.UnprocessableEntity => ProfileOutcome.Rejected,
                    // Unexpected success, redirect, timeout, or upstream failure is not a create receipt.
                    _ => ProfileOutcome.Uncertain,
                };
            }
            catch (ApplicationException error) when (!submitted && error.ErrorCode is InternalError.AuthenticationRequired or InternalError.Forbidden)
            {
                return ProfileOutcome.AccessDenied;
            }
            catch (Exception error) when (IsDependencyFailure(error, cancellationToken)
                || submitted && error is OperationCanceledException)
            {
                return submitted ? ProfileOutcome.Uncertain : ProfileOutcome.Unavailable;
            }
        }

        private async Task<HttpClient?> GetAuthoritativeClientAsync(string endpoint, CancellationTokenSource deadline)
        {
            HttpClient client = authoritativeTransport!.CreateClient();
            deadline.CancelAfter(client.Timeout);
            CancellationToken cancellationToken = deadline.Token;
            try
            {
                // The dedicated client is authority-bound before selecting credentials; an endpoint
                // cannot be an absolute URI, a network-path reference, or carry query/fragment.
                if (client.BaseAddress is not { Scheme: "https", AbsolutePath: "/", UserInfo: "", Query: "", Fragment: "" }
                    || !Uri.TryCreate(Options.Value.ProfileServiceHost, UriKind.Absolute, out Uri? configured)
                    || client.BaseAddress != configured
                    || !ValidEndpoint(endpoint))
                    throw new InvalidOperationException("Invalid authoritative profile endpoint.");
                HttpClient? authenticated = await ConfigureHttpClientAsync(client, cancellationToken);
                if (authenticated != client)
                {
                    authenticated?.Dispose();
                    client.Dispose();
                    return null;
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (client.BaseAddress != configured)
                    throw new InvalidOperationException("The configured Profile authority changed.");
                return client;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        private static bool ValidEndpoint(string endpoint)
            => endpoint.StartsWith('/') && !endpoint.StartsWith("//", StringComparison.Ordinal)
                && endpoint.Length > 1 && !endpoint.EndsWith('/')
                && !endpoint.Contains('\\') && !endpoint.Contains('?') && !endpoint.Contains('#')
                && !endpoint.Split('/').Any(segment => segment is "." or ".." || segment.Contains('%') || segment.Any(Char.IsControl));

        private HttpRequestMessage Request(HttpMethod method, string endpoint, Guid tenant, Guid user)
        {
            Uri relative = new($"{endpoint}/{tenant:D}/{user:D}", UriKind.Relative);
            HttpRequestMessage request = new(method, relative);
            try
            {
                authoritativeTransport!.ConfigureRequest(request);
                if (request.Method != method || request.RequestUri != relative || request.Content != null || request.Headers.Any())
                    throw new InvalidOperationException("The browser Profile setter must configure request options only.");
                request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true, NoCache = true };
                return request;
            }
            catch
            {
                request.Dispose();
                throw;
            }
        }

        private static bool IsFresh(HttpResponseMessage response)
            => response.Headers.CacheControl?.NoStore == true && !(response.Headers.Age is { } age && age > TimeSpan.Zero);

        // Profile authority fields are a flat, case-insensitive logical namespace, even
        // when their durable spelling is preserved. No last-property-wins interpretation.
        private static bool HasUniqueProfileFields(JsonElement profile)
        {
            if (profile.ValueKind != JsonValueKind.Object)
                return false;
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in profile.EnumerateObject())
                if (!names.Add(property.Name))
                    return false;
            return true;
        }

        private static bool MatchesIdentity(JsonElement profile, string name, Guid expected, bool required = true)
        {
            int count = 0;
            foreach (JsonProperty property in profile.EnumerateObject())
            {
                if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (property.Value.ValueKind != JsonValueKind.String || !property.Value.TryGetGuid(out Guid actual) || actual != expected)
                    return false;
                count++;
            }
            return count == 1 || (!required && count == 0);
        }

        private static async Task<byte[]?> ReadBoundedJsonAsync(HttpContent content, CancellationToken cancellationToken)
        {
            string? media = content.Headers.ContentType?.MediaType;
            if (media == null || !(media.Equals("application/json", StringComparison.OrdinalIgnoreCase)
                || media.StartsWith("application/", StringComparison.OrdinalIgnoreCase) && media.EndsWith("+json", StringComparison.OrdinalIgnoreCase))
                || content.Headers.ContentLength > MaximumProfileBytes)
                return null;
            await using Stream stream = await content.ReadAsStreamAsync(cancellationToken);
            using MemoryStream copy = new();
            byte[] buffer = new byte[8192];
            while (true)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, MaximumProfileBytes + 1 - copy.Length)), cancellationToken);
                if (read == 0)
                    return copy.ToArray();
                if (copy.Length + read > MaximumProfileBytes)
                    return null;
                copy.Write(buffer, 0, read);
            }
        }

        private static ProfileOutcome ReadFailure(HttpStatusCode status) => status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => ProfileOutcome.AccessDenied,
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => ProfileOutcome.Rejected,
            _ => ProfileOutcome.Unavailable,
        };

        private static bool IsDependencyFailure(Exception error, CancellationToken cancellationToken)
            => error is HttpRequestException or IOException or TimeoutException or ApplicationException
                || error is OperationCanceledException && !cancellationToken.IsCancellationRequested;

        protected virtual async Task<HttpClient?> GetHttpClientAsync(CancellationToken cancellationToken)
        {
            HttpClient httpClient = httpClientFactory.CreateClient(Constants.DefaultHttpClientName);
            return await ConfigureHttpClientAsync(httpClient, cancellationToken);
        }

        protected abstract Task<HttpClient?> ConfigureHttpClientAsync(HttpClient httpClient, CancellationToken cancellationToken);
    }
}
