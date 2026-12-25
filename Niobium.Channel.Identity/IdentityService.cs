using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Niobium.Identity;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using static Niobium.Channel.Identity.IdentityCredentialTransport;

namespace Niobium.Channel.Identity
{
    public class IdentityService(HttpClient httpClient, IOptions<IdentityServiceOptions> options, ILogger<IdentityService> logger)
    {
        public async Task<AccessTokenResponse> RequestIDTokenAsync(string scheme, string identity, string? credential, CancellationToken? cancellationToken)
        {
            cancellationToken ??= CancellationToken.None;

            string authValue;
            if (scheme == AuthenticationScheme.BasicLoginScheme)
            {
                string cred = credential == null ? string.Empty : credential.Trim();
                byte[] buffer = Encoding.ASCII.GetBytes($"{identity.Trim()}:{cred}");
                authValue = Convert.ToBase64String(buffer);
            }
            else
            {
                authValue = identity;
            }

            Uri url = new($"{options.Value.IDTokenHost}{options.Value.IDTokenEndpoint}");
            using HttpRequestMessage request = new(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue(scheme, authValue);

            using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken.Value);
            AccessTokenResponse result = new() { StatusCode = response.StatusCode };
            if (!TryGetToken(response, out string? token))
            {
                if (!response.IsSuccessStatusCode)
                    result.Error = await ReadFailureCodeAsync(response, cancellationToken.Value);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    return result;
                }

                if (response.StatusCode == HttpStatusCode.Forbidden)
                {
                    AuthenticationHeaderValue? challenge = response.Headers.WwwAuthenticate.SingleOrDefault();
                    if (challenge != null)
                    {
                        _ = Enum.TryParse(challenge.Scheme, out AuthenticationKind challengeKind);
                        result.Challenge = challengeKind;
                        result.ChallengeSubject = challenge.Parameter;
                        return result;
                    }
                }

                return result;
            }
            else
            {
                result.Token = token;
                return result;
            }
        }

        /// <summary>Compatibility entry point. New email UI should inject the typed challenge client.</summary>
        public Task<EmailChallengeResponse> RequestEmailChallengeAsync(string email, CancellationToken cancellationToken = default)
            => new VerifiedEmailChallengeClient(httpClient, options).BeginAsync(email, cancellationToken);

        /// <summary>Compatibility entry point. New email UI should inject the typed challenge client.</summary>
        public Task<AccessTokenResponse> RequestVerifiedEmailTokenAsync(string email, Guid challengeId, string code,
            CancellationToken cancellationToken = default)
            => new VerifiedEmailChallengeClient(httpClient, options).RedeemAsync(new(email, challengeId, code), cancellationToken);

        public async Task<AccessTokenResponse> RefreshAccessTokenAsync(string idToken, CancellationToken? cancellationToken)
        {
            cancellationToken ??= CancellationToken.None;
            IdentityServiceOptions configured = options.Value;
            Uri url = SecureEndpoint($"{configured.AccessTokenHost}{configured.AccessTokenEndpoint}");

            using HttpRequestMessage request = new(HttpMethod.Post, url)
            {
                Content = new FormUrlEncodedContent(TokenExchangeProtocol.CreateParameters(
                    configured.TokenExchangeClientId ?? configured.App.ToString("D"), idToken, configured.TokenExchangeResource ?? configured.AccessTokenAudience)),
            };
            if (configured.TokenExchangeApplicationHeader != null)
            {
                if (configured.App == Guid.Empty || String.IsNullOrWhiteSpace(configured.TokenExchangeApplicationHeader))
                    throw new InvalidOperationException("Application selection requires a configured application and selector header.");
                request.Headers.Add(configured.TokenExchangeApplicationHeader, configured.App.ToString("D"));
            }
            ConfigureCredentialRequest(configured, request);

            using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken.Value);
            AccessTokenResponse result = new() { StatusCode = response.StatusCode };
            if (!response.IsSuccessStatusCode)
            {
                AuthenticationFailure failure = await ReadFailureAsync(response, cancellationToken.Value);
                result.Error = failure.Code;
                // RFC 6749's token endpoint returns 400 for an invalid grant. For
                // the channel client it is an unauthenticated session. Do not
                // reinterpret registration required, transient faults or other errors.
                if (response.StatusCode == HttpStatusCode.BadRequest
                    && (result.Error == TokenExchangeErrorCodes.InvalidGrant
                        || (result.Error == TokenExchangeErrorCodes.InvalidRequest
                            && failure.Reason == TokenExchangeErrorReasons.InvalidSubjectToken)))
                    result.StatusCode = HttpStatusCode.Unauthorized;
                return result;
            }

            TokenExchangeResponse? token = await response.Content.ReadFromJsonAsync(IdentityClientJsonContext.Default.TokenExchangeResponse, cancellationToken.Value);
            if (token == null || String.IsNullOrWhiteSpace(token.AccessToken)
                || token.IssuedTokenType != TokenExchangeProtocol.AccessTokenType
                || !String.Equals(token.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase)
                || token.ExpiresIn <= 0)
                throw new InvalidDataException("Invalid OAuth token exchange response.");

            result.Token = token.AccessToken;
            return result;
        }

        public async Task<ResourceTokenResponse> RequestResourceTokenAsync(string accessToken, ResourceType type, string resource, string? partition, string? id, CancellationToken? cancellationToken)
        {
            cancellationToken ??= CancellationToken.None;

            StringBuilder uri = new($"{options.Value.ResourceTokenHost}{options.Value.ResourceTokenEndpoint}?type={(int)type}&resource={resource.Trim()}");
            if (!string.IsNullOrWhiteSpace(partition))
            {
                uri.Append("&partition=");
                uri.Append(partition);
            }

            if (!string.IsNullOrWhiteSpace(id))
            {
                uri.Append("&id=");
                uri.Append(id);
            }

            HttpRequestMessage request = new(HttpMethod.Get, new Uri(uri.ToString()));
            request.Headers.Authorization = new AuthenticationHeaderValue(AuthenticationScheme.BearerLoginScheme, accessToken);
            HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken.Value);
            ResourceTokenResponse result = new() { StatusCode = response.StatusCode };
            if (!response.IsSuccessStatusCode)
            {
                return result;
            }

            result.Token = await response.Content.ReadFromJsonAsync(IdentityClientJsonContext.Default.StorageSignature, cancellationToken.Value);

            if (result.Token == null)
            {
                logger.LogWarning("Failed to parse StorageSignature from response.");
            }
            return result;
        }

        private static bool TryGetToken(HttpResponseMessage response, [NotNullWhen(true)] out string? token)
        {
            if (response.IsSuccessStatusCode
                && response.Headers.TryGetValues(HeaderNames.Authorization, out IEnumerable<string>? authHeaders)
                && !string.IsNullOrWhiteSpace(authHeaders?.SingleOrDefault())
                && AuthenticationHeaderValue.TryParse(authHeaders!.Single(), out AuthenticationHeaderValue? authHeader)
                && !string.IsNullOrWhiteSpace(authHeader.Parameter))
            {
                token = authHeader.Parameter;
                return true;
            }

            token = null;
            return false;
        }

    }
}
