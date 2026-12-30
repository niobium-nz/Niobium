using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Niobium.Identity;
using static Niobium.Channel.Identity.IdentityCredentialTransport;

namespace Niobium.Channel.Identity;

/// <summary>Posts interactive logins or validates an existing bearer for one registered app.</summary>
/// <remarks>Use a credential-safe client without logging, redirects or unsafe retries. The trusted
/// validator must check the signature, algorithm, issuer, lifetime, exact application audience and
/// subject. Server hosts can pass PrincipalParser.ParseIdentityAssertionAsync. This client does
/// not establish a session, exchange an assertion or retain a password.</remarks>
public sealed class AppLoginClient : IAppLoginClient
{
    private readonly HttpClient httpClient;
    private readonly IdentityAssertionOptions configured;
    private readonly Uri endpoint;
    private readonly Func<string, CancellationToken, Task<bool>>? validateAssertion;

    public AppLoginClient(HttpClient httpClient, IdentityAssertionOptions options,
        Func<string, string, CancellationToken, Task<ClaimsPrincipal>> validateAssertion)
        : this(httpClient, options)
    {
        ArgumentNullException.ThrowIfNull(validateAssertion);
        RequireAppEndpoint();
        this.validateAssertion = async (value, token) =>
        {
            ClaimsPrincipal principal = await validateAssertion(value, configured.App.ToString("D"), token).WaitAsync(token);
            return principal?.Identities.Take(2).ToArray() is [{ IsAuthenticated: true } identity] && HasAppSubject(identity);
        };
    }

    /// <summary>For a host without a local assertion validator, ask the configured Identity
    /// service to validate the original assertion before releasing it to the caller.</summary>
    /// <remarks>The bodyless validation request shares the original deadline. It neither
    /// renews the assertion nor replaces the consuming service's independent exchange.</remarks>
    public static AppLoginClient CreateWithBearerValidation(HttpClient httpClient, IdentityServiceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.IDTokenIssuer) || options.IDTokenAudience != options.App.ToString("D"))
            throw new ArgumentException("Select a trusted issuer and the exact registered application audience.", nameof(options));
        return new AppLoginClient(httpClient, IdentityAssertionOptions.From(options), options.IDTokenIssuer);
    }

    private AppLoginClient(HttpClient httpClient, IdentityAssertionOptions options, string issuer)
        : this(httpClient, options)
    {
        RequireAppEndpoint();
        validateAssertion = async (value, token) =>
        {
            AppLoginResponse validation = await ValidateBearerAsync(value, token);
            return validation.Outcome == AppLoginOutcome.ExistingBearerValidated && MatchesRegistration(value, issuer);
        };
    }

    private void RequireAppEndpoint()
    {
        if (endpoint.AbsolutePath != $"/applications/{configured.App:D}/auth")
            throw new ArgumentException("Select an Identity origin without a path.", "options");
    }

    // The internal structural fixture never releases an assertion.
    internal AppLoginClient(HttpClient httpClient, IdentityAssertionOptions options)
    {
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        configured = options ?? throw new ArgumentNullException(nameof(options));
        if (configured.App == Guid.Empty || string.IsNullOrWhiteSpace(configured.IDTokenHost))
            throw new ArgumentException("An explicitly selected application and Identity origin are required.", nameof(options));
        // Use the same selected origin and app route convention as the existing
        // credential client, not an endpoint or app supplied by the request.
        endpoint = SecureEndpoint($"{configured.IDTokenHost.TrimEnd('/')}/applications/{configured.App:D}/auth");
    }

    public async Task<AppLoginResponse> AuthenticateAsync(AppLoginRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        RefuseExplicitAuthority(httpClient.DefaultRequestHeaders);
        AppLoginWireRequest wire = AppLoginWireContract.Encode(request);
        return await SendAsync(wire.Shape, wire.Json, null, cancellationToken);
    }

    /// <summary>Ask the configured app to validate an existing assertion. A 204 never issues a token.</summary>
    public async Task<AppLoginResponse> ValidateBearerAsync(string assertion, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (validateAssertion is null)
            throw new InvalidOperationException("A configured app login client is required.");
        RefuseExplicitAuthority(httpClient.DefaultRequestHeaders);
        if (!IsSingleBearer(assertion))
            throw new ArgumentException("One bearer assertion is required.", nameof(assertion));
        return await SendAsync(AppLoginWireShape.BearerValidation, default, assertion, cancellationToken);
    }

    private async Task<AppLoginResponse> SendAsync(AppLoginWireShape shape, ReadOnlyMemory<byte> json,
        string? bearer, CancellationToken cancellationToken)
    {
        using ReadOnlyMemoryContent? content = bearer is null ? new(json) : null;
        if (content is not null)
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using HttpRequestMessage message = new(HttpMethod.Post, endpoint) { Content = content };
        try
        {
            ConfigureCredentialRequest(configured.ConfigureBrowserCredentialRequest, message);
        }
        catch (Exception error) when (IsOrdinaryInjectedFailure(error))
        {
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException("The interactive request was canceled.", cancellationToken);
            throw new InvalidOperationException("The configured interactive request was unconfirmed.");
        }
        if (message.Method != HttpMethod.Post || message.RequestUri is not { IsAbsoluteUri: true } selected ||
            !string.Equals(selected.AbsoluteUri, endpoint.AbsoluteUri, StringComparison.Ordinal) ||
            !ReferenceEquals(message.Content, content) ||
            (content is not null && (!TryReadJsonMetadata(content, out long? declaredLength) ||
                (declaredLength is long length && length != json.Length) || content.Headers.ContentLength != json.Length ||
                HasCredentialHeader(content.Headers) || content.Headers.NonValidated.Contains("Host"))))
            throw new InvalidOperationException("The configured interactive request shape is unconfirmed.");
        RefuseExplicitAuthority(message.Headers);
        RefuseExplicitAuthority(httpClient.DefaultRequestHeaders);
        if (bearer is not null)
            message.Headers.Authorization = new AuthenticationHeaderValue(AuthenticationScheme.BearerLoginScheme, bearer);
        using CancellationTokenSource deadline = StartCredentialDeadline(httpClient, cancellationToken);
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            using HttpResponseMessage response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            AppLoginResponse result = await ReadResponseAsync(shape, response, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception error) when (IsOrdinaryInjectedFailure(error))
        {
            // Positively observed caller cancellation wins even if the injected
            // handler reports another ordinary exception concurrently. Then
            // observe the own deadline. Otherwise preserve only uncertainty,
            // not an unrelated cancellation, raw diagnostic or HTTP outcome.
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException("The interactive request was canceled.", cancellationToken);
            if (deadline.IsCancellationRequested)
                throw new OperationCanceledException("The interactive request deadline was reached.", deadline.Token);
            throw new InvalidDataException("The interactive request transport was unconfirmed.");
        }
    }

    private async Task<AppLoginResponse> ReadResponseAsync(AppLoginWireShape shape, HttpResponseMessage response, CancellationToken token)
    {
        HttpStatusCode status = response.StatusCode;
        AppLoginAssertionHeaderEvidence header = ReadHeaderEvidence(response, out string? candidate);
        ReadOnlyMemory<byte> prompt = default;
        if (header == AppLoginAssertionHeaderEvidence.None &&
            ((status == HttpStatusCode.Accepted && shape == AppLoginWireShape.EmailDelivery) ||
             (status == HttpStatusCode.Forbidden && shape == AppLoginWireShape.UsernamePassword)))
        {
            prompt = await ReadPromptAsync(response.Content, token);
            header = ReadHeaderEvidence(response, out _);
        }
        AppLoginResponse result = AppLoginResponse.FromStructuralEvidence(shape, status, header, prompt);
        if (validateAssertion is null)
            return result;
        if (result.RequestedMethod is not null)
            return IsNoStore(response) ? result : AppLoginResponse.Invalid(status);
        if (result.Outcome is not (AppLoginOutcome.InteractiveAssertionCandidate or AppLoginOutcome.ExistingBearerValidationCandidate))
            return result;

        // Only a complete response can qualify. Reading an empty body may surface trailers.
        bool empty = await IsEmptyAsync(response, token);
        if (!empty || response.StatusCode != status || !IsNoStore(response) || ReadHeaderEvidence(response, out string? final) != header ||
            !string.Equals(candidate, final, StringComparison.Ordinal))
            return AppLoginResponse.Invalid(status);
        if (result.Outcome == AppLoginOutcome.ExistingBearerValidationCandidate)
            return AppLoginResponse.Validated();
        if (candidate is null)
            return AppLoginResponse.Invalid(status);

        token.ThrowIfCancellationRequested();
        try
        {
            bool verified = await validateAssertion(candidate, token);
            return verified ? AppLoginResponse.Verified(candidate) : AppLoginResponse.Invalid(status);
        }
        catch (Niobium.ApplicationException error) when (error.ErrorCode == InternalError.AuthenticationRequired)
        {
            // A bad assertion on a 200 is a protocol failure, never a credential rejection by the server.
            return AppLoginResponse.Invalid(status);
        }
    }

    // Only inspect a token after the same app has validated its signature, lifetime
    // and active subject. The client also checks its own pinned registration.
    private bool MatchesRegistration(string value, string issuer)
    {
        try
        {
            JsonWebToken assertion = new(value);
            return assertion.IsSigned && assertion.Alg == SecurityAlgorithms.RsaSha256 &&
                assertion.Issuer == issuer && assertion.Audiences.SequenceEqual([configured.App.ToString("D")], StringComparer.Ordinal) &&
                HasAppSubject(new ClaimsIdentity(assertion.Claims));
        }
        catch (Exception error) when (IsOrdinaryInjectedFailure(error))
        {
            return false;
        }
    }

    private bool HasAppSubject(ClaimsIdentity identity)
    {
        Claim[] subjects = identity.FindAll(ClaimTypes.Sid).Take(2).ToArray();
        Claim[] apps = identity.FindAll(ClaimTypes.GroupSid).Take(2).ToArray();
        return subjects.Length == 1 && Guid.TryParse(subjects[0].Value, out Guid user) && user != Guid.Empty &&
            apps.Length == 1 && Guid.TryParse(apps[0].Value, out Guid app) && app == configured.App;
    }

    private static bool IsNoStore(HttpResponseMessage response) =>
        response.Headers.NonValidated.TryGetValues("Cache-Control", out HeaderStringValues values) &&
        CacheControlHeaderValue.TryParse(string.Join(",", values), out CacheControlHeaderValue? policy) && policy.NoStore;

    private static bool EmptyMetadata(HttpResponseMessage response)
    {
        var headers = response.Content.Headers.NonValidated;
        if (response.Headers.NonValidated.TryGetValues("Transfer-Encoding", out HeaderStringValues encodings) &&
            (response.StatusCode != HttpStatusCode.OK || headers.Contains("Content-Length") || encodings.Count != 1 ||
                !string.Equals(encodings.First(), "chunked", StringComparison.OrdinalIgnoreCase)))
            return false;
        return !headers.Contains("Content-Encoding") &&
            (!headers.TryGetValues("Content-Length", out HeaderStringValues lengths) ||
                (lengths.Count == 1 && lengths.First() == "0"));
    }

    private static async Task<bool> IsEmptyAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (!EmptyMetadata(response))
            return false;
        try
        {
            await response.Content.LoadIntoBufferAsync(1, token);
            byte[] body = await response.Content.ReadAsByteArrayAsync(token);
            return body.Length == 0 && EmptyMetadata(response);
        }
        catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            return false;
        }
    }

    // Sanitize ordinary injected callback/handler/content failures only at
    // their boundary. Do not convert fatal process/runtime failures or the
    // preceding deliberate local request guards into transport outcomes.
    private static bool IsOrdinaryInjectedFailure(Exception error) =>
        error is not (OutOfMemoryException or StackOverflowException or AccessViolationException);

    private static bool HasCredentialHeader(HttpHeaders headers) => headers.NonValidated.Contains("Authorization") ||
        headers.NonValidated.Contains(Niobium.Identity.Constants.IDTokenHeaderKey);

    private static void RefuseExplicitAuthority(HttpRequestHeaders headers)
    {
        // The ordinary configured client derives Host/authority from the fixed
        // URI. No explicit alternative or duplicate Host selector is necessary.
        if (HasCredentialHeader(headers) || headers.NonValidated.Contains("Host") ||
            headers.NonValidated.Contains("Cookie") || headers.NonValidated.Contains("Transfer-Encoding"))
            throw new InvalidOperationException("The app login request cannot override authority, credentials or framing.");
    }

    private static bool TryReadJsonMetadata(HttpContent content, out long? declaredLength)
    {
        declaredLength = null;
        var headers = content.Headers.NonValidated;
        if (!headers.TryGetValues("Content-Type", out HeaderStringValues types) || types.Count != 1 ||
            !MediaTypeHeaderValue.TryParse(types.First(), out MediaTypeHeaderValue? type) ||
            !string.Equals(type.MediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
            headers.Contains("Content-Encoding"))
            return false;
        NameValueHeaderValue[] charsets = type.Parameters.Where(p => string.Equals(p.Name, "charset", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (charsets.Length > 1)
            return false;
        if (charsets.Length == 1)
        {
            string charset = charsets[0].Value ?? string.Empty;
            if (charset.Length >= 2 && charset[0] == '"' && charset[^1] == '"')
                charset = charset[1..^1];
            if (!string.Equals(charset, "utf-8", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        if (headers.TryGetValues("Content-Length", out HeaderStringValues lengths))
        {
            if (lengths.Count != 1 || !long.TryParse(lengths.First(), NumberStyles.None, CultureInfo.InvariantCulture, out long value) || value < 0)
                return false;
            declaredLength = value;
        }
        return true;
    }

    private static AppLoginAssertionHeaderEvidence ReadHeaderEvidence(HttpResponseMessage response, out string? candidate)
    {
        candidate = null;
        if (response.Headers.NonValidated.Contains(Niobium.Identity.Constants.IDTokenHeaderKey) ||
            HasCredentialHeader(response.Content.Headers) || HasCredentialHeader(response.TrailingHeaders))
            return AppLoginAssertionHeaderEvidence.InvalidOrMultiple;
        if (!response.Headers.NonValidated.TryGetValues("Authorization", out HeaderStringValues values))
            return AppLoginAssertionHeaderEvidence.None;
        if (response.StatusCode != HttpStatusCode.OK)
            return AppLoginAssertionHeaderEvidence.InvalidOrMultiple;
        candidate = ReadSingleBearerCandidate(values);
        return IsSingleBearer(candidate) ? AppLoginAssertionHeaderEvidence.SingleCandidate : AppLoginAssertionHeaderEvidence.InvalidOrMultiple;
    }

    private static bool IsSingleBearer(string? candidate)
    {
        if (candidate is not { Length: > 0 and <= MaximumBearerCharacters })
            return false;
        int padding = candidate.IndexOf('=');
        if (padding < 0)
            padding = candidate.Length;
        if (padding == 0)
            return false;
        for (int i = 0; i < candidate.Length; i++)
        {
            char c = candidate[i];
            if (i < padding ? !(char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~' or '+' or '/') : c != '=')
                return false;
        }
        return true;
    }

    private static async Task<ReadOnlyMemory<byte>> ReadPromptAsync(HttpContent content, CancellationToken token)
    {
        if (!TryReadJsonMetadata(content, out long? declaredLength) || declaredLength > AppLoginWireResponse.PromptLimitBytes)
            return ReadOnlyMemory<byte>.Empty;
        // Reuse the established bounded HttpContent buffering policy. A
        // handler may prebuffer ReadAsStreamAsync; do not assume it streams.
        // This bounds retained prompt bytes, not a transport's internal reads.
        try
        {
            await content.LoadIntoBufferAsync(AppLoginWireResponse.PromptLimitBytes, token);
            byte[] body = await content.ReadAsByteArrayAsync(token);
            if (!TryReadJsonMetadata(content, out long? finalLength) || body.Length > AppLoginWireResponse.PromptLimitBytes ||
                (declaredLength is long length && (length != body.Length || finalLength != declaredLength)) ||
                (finalLength is long final && final != body.Length))
                return ReadOnlyMemory<byte>.Empty;
            return body;
        }
        catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

    }
}
