using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Net.Http.Headers;
using Niobium.Identity;
using System.Text.Json;

namespace Niobium.Channel.Identity
{
    internal static class IdentityCredentialTransport
    {
        internal readonly record struct AuthenticationFailure(string? Code, string? Reason);

        // Standard resilience's total timeout applies to sending/headers, not
        // ResponseHeadersRead body streaming. Start a request-wide deadline
        // before sending; respect a shorter HttpClient.Timeout and caller token.
        internal static CancellationTokenSource StartCredentialDeadline(HttpClient client, CancellationToken caller)
        {
            CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(caller);
            TimeSpan cap = TimeSpan.FromSeconds(30);
            if (client.Timeout != Timeout.InfiniteTimeSpan && client.Timeout < cap)
                cap = client.Timeout;
            deadline.CancelAfter(cap);
            return deadline;
        }

        internal const int MaximumBearerCharacters = 8192;
        internal const int MaximumExchangeResponseBytes = 256 * 1024;

        internal static async Task<TokenExchangeResponse> ReadExchangeAsync(HttpResponseMessage response, CancellationToken token)
        {
            if (!String.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid token exchange response.");

            try
            {
                await response.Content.LoadIntoBufferAsync(MaximumExchangeResponseBytes, token);
                using Stream stream = await response.Content.ReadAsStreamAsync(token);
                using JsonDocument document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("Invalid token exchange response.");
                // Reject ambiguous recognized fields while permitting RFC
                // extension properties that the client does not consume.
                HashSet<string> recognized = new(StringComparer.OrdinalIgnoreCase)
                    { "access_token", "issued_token_type", "token_type", "expires_in", "scope" };
                HashSet<string> fields = new(StringComparer.OrdinalIgnoreCase);
                foreach (JsonProperty property in document.RootElement.EnumerateObject())
                    if (recognized.Contains(property.Name) && !fields.Add(property.Name))
                        throw new InvalidDataException("Invalid token exchange response.");
                TokenExchangeResponse? result = document.RootElement.Deserialize(IdentityClientJsonContext.Default.TokenExchangeResponse);
                if (result == null || String.IsNullOrWhiteSpace(result.AccessToken)
                    || result.IssuedTokenType != TokenExchangeProtocol.AccessTokenType
                    || !String.Equals(result.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase)
                    || result.ExpiresIn <= 0)
                    throw new InvalidDataException("Invalid token exchange response.");
                return result;
            }
            catch (Exception ex) when (ex is JsonException or HttpRequestException or IOException)
            {
                throw new InvalidDataException("Invalid token exchange response.");
            }
        }


        internal static Uri SecureEndpoint(string endpoint)
        {
            Uri url = new(endpoint);
            if ((url.Scheme != Uri.UriSchemeHttps && !(url.IsLoopback && url.Scheme == Uri.UriSchemeHttp))
                || url.UserInfo.Length != 0 || url.Fragment.Length != 0 || url.Query.Length != 0)
                throw new InvalidOperationException("The credential endpoint must be HTTPS without credentials, query or fragment.");
            return url;
        }

        internal static void ConfigureCredentialRequest(IdentityServiceOptions configured, HttpRequestMessage request)
            => ConfigureCredentialRequest(configured.ConfigureBrowserTokenExchangeRequest, request);

        internal static void ConfigureCredentialRequest(Action<HttpRequestMessage>? configureBrowser, HttpRequestMessage request)
        {
            if (OperatingSystem.IsBrowser())
            {
                Action<HttpRequestMessage> configure = configureBrowser
                    ?? throw new InvalidOperationException("The browser credential transport must disable redirects.");
                configure(request);
            }
            else
            {
                request.Headers.CacheControl = new() { NoStore = true };
            }
        }


        // POST assertion acquisition is shared across method-specific credential adapters.
        // Do not retry or redirect an unsafe credential POST; retain its exact method grammar.
        internal static async Task<AccessTokenResponse> RequestAssertionAsync(HttpClient client,
            IdentityAssertionOptions configured, string envelope, CancellationToken token)
        {
            Uri url = SecureEndpoint($"{configured.IDTokenHost}{configured.IDTokenEndpoint}");
            using HttpRequestMessage request = new(HttpMethod.Post, url);
            byte[] bytes = Encoding.UTF8.GetBytes(envelope);
            try
            {
                request.Headers.Authorization = new AuthenticationHeaderValue(AuthenticationScheme.BasicLoginScheme,
                    Convert.ToBase64String(bytes));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
            ConfigureCredentialRequest(configured.ConfigureBrowserCredentialRequest, request);
            using CancellationTokenSource deadline = StartCredentialDeadline(client, token);
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            AccessTokenResponse result = new() { StatusCode = response.StatusCode };
            if (!response.IsSuccessStatusCode)
                result.Error = await ReadFailureCodeAsync(response, deadline.Token);
            if (response.StatusCode == HttpStatusCode.OK
                && response.Headers.TryGetValues(HeaderNames.Authorization, out IEnumerable<string>? values))
            {
                if (ReadSingleBearerCandidate(values) is { } assertion)
                    result.Token = assertion;
            }
            return result;
        }

        // Preserve the existing scalar client's exact header grammar. The typed
        // client still has to validate a candidate before returning a credential.
        internal static string? ReadSingleBearerCandidate(IEnumerable<string> values)
        {
            string[] headers = values.Take(2).ToArray();
            if (headers.Length == 1 && AuthenticationHeaderValue.TryParse(headers[0], out AuthenticationHeaderValue? bearer)
                && String.Equals(bearer.Scheme, AuthenticationScheme.BearerLoginScheme, StringComparison.OrdinalIgnoreCase)
                && bearer.Parameter is { Length: > 0 and <= MaximumBearerCharacters } assertion
                && assertion.All(c => Char.IsAscii(c) && !Char.IsWhiteSpace(c) && !Char.IsControl(c)))
                return assertion;
            return null;
        }

        internal static async Task<string?> ReadFailureCodeAsync(HttpResponseMessage response, CancellationToken token)
            => (await ReadFailureAsync(response, token)).Code;

        // Keep status authoritative. Never expose raw error bodies or interpret
        // duplicate/malformed properties as authentication outcomes.
        internal static async Task<AuthenticationFailure> ReadFailureAsync(HttpResponseMessage response, CancellationToken token)
        {
            if (!String.Equals(response.Content.Headers.ContentType?.MediaType,
                "application/json", StringComparison.OrdinalIgnoreCase))
                return default;

            try
            {
                await response.Content.LoadIntoBufferAsync(4096, token);
                using Stream stream = await response.Content.ReadAsStreamAsync(token);
                using JsonDocument document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    return default;

                string? Read(string key)
                {
                    JsonProperty[] matches = document.RootElement.EnumerateObject().Where(p => p.NameEquals(key)).ToArray();
                    if (matches.Length != 1 || matches[0].Value.ValueKind != JsonValueKind.String)
                        return null;
                    string? code = matches[0].Value.GetString();
                    return code is { Length: > 0 and <= 128 }
                        && code.All(c => Char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')
                        ? code : null;
                }

                return new(Read("error"), Read("niobium_error_reason"));
            }
            catch (Exception ex) when (ex is JsonException or IOException or HttpRequestException)
            {
                return default;
            }
        }
    }
}
