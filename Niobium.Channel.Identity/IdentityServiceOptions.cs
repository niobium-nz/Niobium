namespace Niobium.Channel.Identity
{
    public class IdentityServiceOptions
    {
        public const string DefaultLoginUri = "/login";

        public required Guid App { get; set; }

        public string? PlatformAPIEndpoint { get; set; }

        public required string IDTokenHost { get; set; }

        public required string IDTokenEndpoint { get; set; } = Niobium.Identity.Constants.DefaultIDTokenEndpoint;

        public required string AccessTokenHost { get; set; }

        public required string AccessTokenEndpoint { get; set; } = Niobium.Identity.Constants.DefaultAccessTokenEndpoint;

        public required string ResourceTokenHost { get; set; }

        public required string ResourceTokenEndpoint { get; set; } = Niobium.Identity.Constants.DefaultResourceTokenEndpoint;

        public string IDTokenAudience { get; set; } = Niobium.Identity.Constants.DefaultIDTokenAudience;

        public string IDTokenIssuer { get; set; } = Niobium.Identity.Constants.DefaultIDTokenIssuer;

        public string AccessTokenAudience { get; set; } = Niobium.Identity.Constants.DefaultAccessTokenAudience;

        public string AccessTokenIssuer { get; set; } = Niobium.Identity.Constants.DefaultAccessTokenIssuer;

        /// <summary>Registered public client ID; defaults to the configured application GUID.</summary>
        public string? TokenExchangeClientId { get; set; }

        /// <summary>Optional registered-application selector header used on application exchange; value is the configured App GUID.</summary>
        public string? TokenExchangeApplicationHeader { get; set; }

        /// <summary>Public HTTPS resource requested in an exchange. Null falls back to AccessTokenAudience for existing integrations.</summary>
        public string? TokenExchangeResource { get; set; }

        /// <summary>Browser credential transport hook. The host must disable redirects and caching for these requests.</summary>
        public Action<HttpRequestMessage>? ConfigureBrowserTokenExchangeRequest { get; set; }

        public string LoginUri { get; set; } = DefaultLoginUri;

        public TimeSpan MaxClockSkewTolerence { get; set; } = TimeSpan.FromMinutes(5);

        public void Validate()
        {
            ArgumentNullException.ThrowIfNull(IDTokenHost, nameof(IDTokenHost));
            IDTokenHost = IDTokenHost.Trim();
            if (IDTokenHost.EndsWith('/'))
            {
                IDTokenHost = IDTokenHost[..^1];
            }

            ArgumentNullException.ThrowIfNull(AccessTokenHost, nameof(AccessTokenHost));
            AccessTokenHost = AccessTokenHost.Trim();
            if (AccessTokenHost.EndsWith('/'))
            {
                AccessTokenHost = AccessTokenHost[..^1];
            }

            ArgumentNullException.ThrowIfNull(ResourceTokenHost, nameof(ResourceTokenHost));
            ResourceTokenHost = ResourceTokenHost.Trim();
            if (ResourceTokenHost.EndsWith('/'))
            {
                ResourceTokenHost = ResourceTokenHost[..^1];
            }

            ArgumentNullException.ThrowIfNull(IDTokenEndpoint, nameof(IDTokenEndpoint));
            IDTokenEndpoint = IDTokenEndpoint.Trim();
            if (!IDTokenEndpoint.StartsWith('/'))
            {
                IDTokenEndpoint = $"/{IDTokenEndpoint}";
            }

            ArgumentNullException.ThrowIfNull(AccessTokenEndpoint, nameof(AccessTokenEndpoint));
            AccessTokenEndpoint = AccessTokenEndpoint.Trim();
            if (!AccessTokenEndpoint.StartsWith('/'))
            {
                AccessTokenEndpoint = $"/{AccessTokenEndpoint}";
            }

            ArgumentNullException.ThrowIfNull(ResourceTokenEndpoint, nameof(ResourceTokenEndpoint));
            ResourceTokenEndpoint = ResourceTokenEndpoint.Trim();
            if (!ResourceTokenEndpoint.StartsWith('/'))
            {
                ResourceTokenEndpoint = $"/{ResourceTokenEndpoint}";
            }

            ArgumentNullException.ThrowIfNull(LoginUri, nameof(LoginUri));
            LoginUri = LoginUri.Trim();
            if (!LoginUri.StartsWith('/'))
            {
                LoginUri = $"/{LoginUri}";
            }
        }
    }
}
