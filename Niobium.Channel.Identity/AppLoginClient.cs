using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Niobium.Identity;
using static Niobium.Channel.Identity.IdentityCredentialTransport;

namespace Niobium.Channel.Identity;

/// <summary>Unregistered typed interactive request and structural response seam.</summary>
/// <remarks>The caller must supply the existing credential-safe configured client
/// (no logging, redirects or unsafe retry). This source does not register a
/// client, validate assertions, expose a bearer value or establish a session.</remarks>
internal sealed class AppLoginClient : IAppLoginClient
{
    private readonly HttpClient httpClient;
    private readonly IdentityAssertionOptions configured;
    private readonly Uri endpoint;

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
        using ReadOnlyMemoryContent content = new(wire.Json);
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
            !ReferenceEquals(message.Content, content) || !TryReadJsonMetadata(content, out long? declaredLength) ||
            (declaredLength is long length && length != wire.Json.Length) || content.Headers.ContentLength != wire.Json.Length ||
            HasCredentialHeader(content.Headers) || content.Headers.NonValidated.Contains("Host"))
            throw new InvalidOperationException("The configured interactive request shape is unconfirmed.");
        RefuseExplicitAuthority(message.Headers);
        RefuseExplicitAuthority(httpClient.DefaultRequestHeaders);
        using CancellationTokenSource deadline = StartCredentialDeadline(httpClient, cancellationToken);
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            using HttpResponseMessage response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            AppLoginAssertionHeaderEvidence header = ReadHeaderEvidence(response);
            ReadOnlyMemory<byte> prompt = ReadOnlyMemory<byte>.Empty;
            if (header == AppLoginAssertionHeaderEvidence.None &&
                ((response.StatusCode == HttpStatusCode.Accepted && wire.Shape == AppLoginWireShape.EmailDelivery) ||
                 (response.StatusCode == HttpStatusCode.Forbidden && wire.Shape == AppLoginWireShape.UsernamePassword)))
            {
                prompt = await ReadPromptAsync(response.Content, deadline.Token);
                // A complete positive prompt may not carry a contradictory
                // credential field in the now-observed response trailers.
                header = ReadHeaderEvidence(response);
            }
            deadline.Token.ThrowIfCancellationRequested();
            // Deliberately do not read the 200 body or any unobserved trailers.
            // This is header-only candidate evidence, never an assertion value
            // or a complete verified authentication response.
            return AppLoginResponse.FromStructuralEvidence(wire.Shape, response.StatusCode, header, prompt);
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
        if (HasCredentialHeader(headers) || headers.NonValidated.Contains("Host"))
            throw new InvalidOperationException("The interactive request must not include a separate authority or existing credential header.");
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

    private static AppLoginAssertionHeaderEvidence ReadHeaderEvidence(HttpResponseMessage response)
    {
        if (response.Headers.NonValidated.Contains(Niobium.Identity.Constants.IDTokenHeaderKey) ||
            HasCredentialHeader(response.Content.Headers) || HasCredentialHeader(response.TrailingHeaders))
            return AppLoginAssertionHeaderEvidence.InvalidOrMultiple;
        if (!response.Headers.NonValidated.TryGetValues("Authorization", out HeaderStringValues values))
            return AppLoginAssertionHeaderEvidence.None;
        if (response.StatusCode != HttpStatusCode.OK)
            return AppLoginAssertionHeaderEvidence.InvalidOrMultiple;
        string? candidate = ReadSingleBearerCandidate(values);
        if (candidate is null)
            return AppLoginAssertionHeaderEvidence.InvalidOrMultiple;
        // Unlike the old scalar value-returning path, this is simply a single
        // RFC bearer token shape. Reject a composite value rather than calling
        // it a positive candidate. No signature, claim or identity is checked.
        int padding = candidate.IndexOf('=');
        if (padding < 0)
            padding = candidate.Length;
        if (padding == 0)
            return AppLoginAssertionHeaderEvidence.InvalidOrMultiple;
        for (int i = 0; i < candidate.Length; i++)
        {
            char c = candidate[i];
            if (i < padding ? !(char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~' or '+' or '/') : c != '=')
                return AppLoginAssertionHeaderEvidence.InvalidOrMultiple;
        }
        return AppLoginAssertionHeaderEvidence.SingleCandidate;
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
