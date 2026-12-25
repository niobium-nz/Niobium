using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Niobium.Identity;

namespace Niobium.Platform.Identity
{
    /// <summary>
    /// Parsed public-client exchange request. Parsing alone does not authenticate a client,
    /// validate its assertion, or authorize any resource or scope.
    /// </summary>
    public sealed class TokenExchangeRequest
    {
        public required string ClientId { get; init; }
        public required string SubjectToken { get; init; }
        public required string Resource { get; init; }
        public string? Scope { get; init; }

        /// <summary>Parses the supported RFC 8693 subset without accepting ambiguous parameters.</summary>
        public static bool TryParse(IFormCollection form, [NotNullWhen(true)] out TokenExchangeRequest? request, out string error)
        {
            request = null;
            error = TokenExchangeErrorCodes.InvalidRequest;
            if (form.Any(field => field.Value.Count != 1))
                return false;

            string? Value(string key) => form.Keys.Contains(key, StringComparer.Ordinal) ? form[key][0] : null;

            string? grantType = Value("grant_type");
            if (String.IsNullOrWhiteSpace(grantType))
                return false;
            if (grantType != TokenExchangeProtocol.GrantType)
            {
                error = TokenExchangeErrorCodes.UnsupportedGrantType;
                return false;
            }

            string? client = Value("client_id");
            string? subject = Value("subject_token");
            string? resource = Value("resource");
            string? subjectType = Value("subject_token_type");
            string? requestedType = Value("requested_token_type");
            if (String.IsNullOrWhiteSpace(client) || String.IsNullOrWhiteSpace(subject)
                || subjectType != TokenExchangeProtocol.SubjectTokenType
                || (requestedType != null && requestedType != TokenExchangeProtocol.AccessTokenType)
                || Value("actor_token") != null || Value("actor_token_type") != null)
                return false;

            if (Value("client_secret") != null || Value("client_assertion") != null || Value("client_assertion_type") != null)
            {
                error = TokenExchangeErrorCodes.InvalidClient;
                return false;
            }

            if (!TokenExchangeProtocol.IsResourceIdentifier(resource) || Value("audience") != null)
            {
                error = TokenExchangeErrorCodes.InvalidTarget;
                return false;
            }

            request = new TokenExchangeRequest
            {
                ClientId = client,
                SubjectToken = subject,
                Resource = resource!,
                Scope = Value("scope"),
            };
            error = String.Empty;
            return true;
        }
    }
}
