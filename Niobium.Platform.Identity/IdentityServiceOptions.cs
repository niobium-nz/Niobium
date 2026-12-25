namespace Niobium.Platform.Identity
{
    public class IdentityServiceOptions
    {
        public static IdentityServiceOptions? Instance { get; set; }

        public string IDTokenEndpoint { get; set; } = Niobium.Identity.Constants.DefaultIDTokenEndpoint;

        public string AccessTokenEndpoint { get; set; } = Niobium.Identity.Constants.DefaultAccessTokenEndpoint;

        public string ResourceTokenEndpoint { get; set; } = Niobium.Identity.Constants.DefaultResourceTokenEndpoint;

        public string IDTokenAudience { get; set; } = Niobium.Identity.Constants.DefaultIDTokenAudience;

        public string IDTokenIssuer { get; set; } = Niobium.Identity.Constants.DefaultIDTokenIssuer;

        public string AccessTokenAudience { get; set; } = Niobium.Identity.Constants.DefaultAccessTokenAudience;

        public string AccessTokenIssuer { get; set; } = Niobium.Identity.Constants.DefaultAccessTokenIssuer;

        /// <summary>Explicit public integration client IDs allowed to exchange assertions for this service.</summary>
        public string[] TokenExchangeClientIds { get; set; } = [];

        /// <summary>Registered logical Identity applications; null preserves the single IDTokenAudience configuration. An empty registry allows none.</summary>
        public Guid[]? TokenExchangeApplicationIds { get; set; }

        /// <summary>Optional request header selecting one registered application before assertion validation.</summary>
        public string? TokenExchangeApplicationHeader { get; set; }

        /// <summary>Exact external HTTPS token exchange resource. Null uses AccessTokenAudience for legacy single-resource deployments.</summary>
        public string? TokenExchangeResource { get; set; }

        /// <summary>Maximum accepted subject assertion characters, within the exchange form's byte limit.</summary>
        public int TokenExchangeSubjectTokenMaximumLength { get; set; } = 65536;

        /// <summary>Use RFC 8693 invalid_request for rejected subject assertions. Enable after
        /// channel clients understand the Niobium subject-rejection reason; default retains
        /// the existing invalid_grant behavior for a coordinated rollout.</summary>
        public bool UseRfc8693SubjectTokenErrors { get; set; }

        public string DefaultRole { get; set; } = Niobium.Identity.Constants.DefaultRole;

        public string? AccessTokenSecret { get; set; }

        public string? IDTokenPublicKey { get; set; }

        public string? IDTokenPrivateKey { get; set; }

        public string? IDTokenPrivateKeyPasscode { get; set; }

        public TimeSpan TokenValidity { get; set; } = TimeSpan.FromHours(8);

        public void Validate()
        {
            if (string.IsNullOrEmpty(IDTokenPrivateKey))
            {
                ArgumentNullException.ThrowIfNull(IDTokenPublicKey, nameof(IDTokenPublicKey));
                ArgumentNullException.ThrowIfNull(AccessTokenSecret, nameof(AccessTokenSecret));
            }
        }
    }
}
