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
    internal HttpMessageHandler Handler { get; }

    internal AuthoritativeProfileTransport(ProfileOptions options) : this(options, CreateHandler()) { }

    private static SocketsHttpHandler CreateHandler()
    {
        if (OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("Authoritative Profile transport requires a native or server host.");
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
    internal AuthoritativeProfileTransport(ProfileOptions options, HttpMessageHandler handler)
    {
        host = new Uri(options.ProfileServiceHost, UriKind.Absolute);
        timeout = options.AuthoritativeTimeout;
        if (timeout <= TimeSpan.Zero || timeout > MaximumDuration)
            throw new ArgumentOutOfRangeException(nameof(options), "Authoritative Profile timeout must be finite and at most thirty seconds.");
        Handler = handler;
    }

    internal HttpClient CreateClient() => new(Handler, disposeHandler: false) { BaseAddress = host, Timeout = timeout };

    public void Dispose() => Handler.Dispose();
}
