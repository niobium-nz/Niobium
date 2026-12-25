namespace Niobium.Channel.Identity
{
    /// <summary>Immutable application-specific configuration for obtaining an Identity
    /// assertion. A caller that only acquires assertions need not configure token exchange
    /// or resource endpoints. Select the registered Identity origin and application before
    /// constructing the client; do not derive either from untrusted credential input.</summary>
    public sealed record IdentityAssertionOptions(Guid App, string IDTokenHost, string IDTokenEndpoint,
        Action<HttpRequestMessage>? ConfigureBrowserCredentialRequest = null)
    {
        public override string ToString() => nameof(IdentityAssertionOptions);

        internal static IdentityAssertionOptions From(IdentityServiceOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            return new(options.App, options.IDTokenHost, options.IDTokenEndpoint, options.ConfigureBrowserTokenExchangeRequest);
        }
    }
}
