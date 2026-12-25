using System.Text.Json.Serialization;

namespace Niobium.Identity
{
    /// <summary>RFC 8693 wire values for exchanging a Niobium authentication assertion.</summary>
    public static class TokenExchangeProtocol
    {
        public const string GrantType = "urn:ietf:params:oauth:grant-type:token-exchange";
        // Identity currently issues a proprietary signed JWT, not an OpenID Connect ID token.
        public const string SubjectTokenType = "urn:ietf:params:oauth:token-type:jwt";
        public const string AccessTokenType = "urn:ietf:params:oauth:token-type:access_token";

        /// <summary>Niobium service resources are explicit HTTPS identifiers, never wildcard audiences.</summary>
        public static bool IsResourceIdentifier(string? value)
            => Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
                && uri.Scheme == Uri.UriSchemeHttps
                && uri.UserInfo.Length == 0
                && uri.Fragment.Length == 0
                && !value.Any(char.IsWhiteSpace);

        /// <summary>Builds the form parameters for a public, statically registered integration.</summary>
        public static Dictionary<string, string> CreateParameters(string clientId, string subjectToken, string resource, string? scope = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
            ArgumentException.ThrowIfNullOrWhiteSpace(subjectToken);
            if (!IsResourceIdentifier(resource))
                throw new ArgumentException("An explicit HTTPS resource is required.", nameof(resource));

            Dictionary<string, string> parameters = new(StringComparer.Ordinal)
            {
                ["grant_type"] = GrantType,
                ["client_id"] = clientId,
                ["subject_token"] = subjectToken,
                ["subject_token_type"] = SubjectTokenType,
                ["requested_token_type"] = AccessTokenType,
                ["resource"] = resource,
            };
            if (!String.IsNullOrWhiteSpace(scope))
                parameters.Add("scope", scope);
            return parameters;
        }
    }

    /// <summary>RFC 8693 success response. Do not log or persist the response body.</summary>
    public sealed class TokenExchangeResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = String.Empty;

        [JsonPropertyName("issued_token_type")]
        public string IssuedTokenType { get; set; } = String.Empty;

        [JsonPropertyName("token_type")]
        public string TokenType { get; set; } = String.Empty;

        [JsonPropertyName("expires_in")]
        public long ExpiresIn { get; set; }

        [JsonPropertyName("scope")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Scope { get; set; }
    }

    /// <summary>Known token-exchange wire codes. Error response strings remain extensible;
    /// internal business outcomes, such as TokenExchangeEligibility, are separate values.</summary>
    public static class TokenExchangeErrorCodes
    {
        // RFC 6749 section 5.2, used by RFC 8693 section 2.2.2.
        public const string InvalidRequest = "invalid_request";
        public const string InvalidClient = "invalid_client";
        public const string InvalidGrant = "invalid_grant";
        public const string InvalidScope = "invalid_scope";
        public const string UnsupportedGrantType = "unsupported_grant_type";

        // RFC 8693 section 2.2.2.
        public const string InvalidTarget = "invalid_target";

        // RFC 6749 authorization-endpoint vocabulary, reused here for HTTP 503.
        public const string TemporarilyUnavailable = "temporarily_unavailable";

        // Existing Niobium application extension (not a standardized OAuth code).
        public const string RegistrationRequired = "registration_required";
    }

    /// <summary>Niobium's optional error reason extension, distinct from OAuth wire error values.</summary>
    public static class TokenExchangeErrorReasons
    {
        public const string InvalidSubjectToken = "invalid_subject_token";
    }

    /// <summary>OAuth error response without sensitive input or validation details.</summary>
    public sealed class TokenExchangeError
    {
        [JsonPropertyName("error")]
        public string Error { get; set; } = String.Empty;

        [JsonPropertyName("niobium_error_reason")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Reason { get; set; }
    }
}
