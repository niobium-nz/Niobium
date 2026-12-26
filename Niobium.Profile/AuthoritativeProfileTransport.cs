namespace Niobium.Profile;

/// <summary>
/// Container-owned transport for authoritative requests. Deliberately independent of generic
/// HttpClientFactory defaults: arbitrary handlers or overridden factories cannot replay a
/// conditional mutation. Only the shared composition creates this transport.
/// </summary>
public sealed class AuthoritativeProfileTransport : IDisposable
{
    internal static readonly TimeSpan MaximumDuration = TimeSpan.FromSeconds(30);
    private readonly Uri host;
    private readonly TimeSpan timeout;
    private readonly bool browser;
    private readonly Action<HttpRequestMessage, string, object>? setBrowserOption;
    private readonly Action<HttpRequestMessage, bool>? setBrowserStreaming;
    internal HttpMessageHandler Handler { get; }
    internal bool IsAvailable => !browser || setBrowserOption != null && setBrowserStreaming != null;

    internal AuthoritativeProfileTransport(ProfileOptions options)
        : this(options, CreateHandler(), OperatingSystem.IsBrowser()) { }

    private static HttpMessageHandler CreateHandler()
    {
        // Browser HttpClientHandler selects the runtime's Fetch transport. It cannot use
        // native SocketsHttpHandler properties, so require explicit per-request browser setters.
        if (OperatingSystem.IsBrowser())
            return new HttpClientHandler();
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            Credentials = null,
            DefaultProxyCredentials = null,
            PreAuthenticate = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };
    }

    // Internal fixture seam; public/custom callers cannot replace the production handler.
    internal AuthoritativeProfileTransport(ProfileOptions options, HttpMessageHandler handler, bool browser = false)
    {
        this.browser = browser;
        setBrowserOption = options.SetBrowserAuthoritativeRequestOption;
        setBrowserStreaming = options.SetBrowserAuthoritativeResponseStreaming;
        host = new Uri(options.ProfileServiceHost, UriKind.Absolute);
        timeout = options.AuthoritativeTimeout;
        if (timeout <= TimeSpan.Zero || timeout > MaximumDuration)
            throw new ArgumentOutOfRangeException(nameof(options), "Authoritative Profile timeout must be finite and at most thirty seconds.");
        Handler = handler;
    }

    internal HttpClient CreateClient() => new(Handler, disposeHandler: false) { BaseAddress = host, Timeout = timeout };

    internal void ConfigureRequest(HttpRequestMessage request)
    {
        if (!browser)
            return;
        if (!IsAvailable)
            throw new InvalidOperationException("The browser Profile transport requires its supported request-option and streaming setters.");
        // The host supplies the official interop setters, not the option values. Explicit
        // values protect authority, freshness and response-size boundaries in browser Fetch.
        setBrowserOption!(request, "redirect", "error");
        setBrowserOption!(request, "cache", "no-store");
        setBrowserOption!(request, "credentials", "omit");
        setBrowserStreaming!(request, true);
    }

    public void Dispose() => Handler.Dispose();
}
