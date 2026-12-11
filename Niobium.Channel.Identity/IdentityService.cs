using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Niobium.Identity;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;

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
            HttpRequestMessage request = new(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue(scheme, authValue);

            HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken.Value);
            AccessTokenResponse result = new() { StatusCode = response.StatusCode };
            if (!TryGetToken(response, out string? token))
            {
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

        public async Task<AccessTokenResponse> RefreshAccessTokenAsync(string idToken, CancellationToken? cancellationToken)
        {
            cancellationToken ??= CancellationToken.None;
            IdentityServiceOptions configured = options.Value;
            Uri url = new($"{configured.AccessTokenHost}{configured.AccessTokenEndpoint}");
            if ((url.Scheme != Uri.UriSchemeHttps && !(url.IsLoopback && url.Scheme == Uri.UriSchemeHttp))
                || url.UserInfo.Length != 0 || url.Fragment.Length != 0 || url.Query.Length != 0)
                throw new InvalidOperationException("The token endpoint must be HTTPS without credentials, query or fragment.");

            using HttpRequestMessage request = new(HttpMethod.Post, url)
            {
                Content = new FormUrlEncodedContent(TokenExchangeProtocol.CreateParameters(
                    configured.TokenExchangeClientId ?? configured.App.ToString("D"), idToken, configured.AccessTokenAudience)),
            };
            if (OperatingSystem.IsBrowser())
            {
                Action<HttpRequestMessage> configure = configured.ConfigureBrowserTokenExchangeRequest
                    ?? throw new InvalidOperationException("The browser token exchange transport must disable redirects.");
                configure(request);
            }

            using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken.Value);
            AccessTokenResponse result = new() { StatusCode = response.StatusCode };
            if (!response.IsSuccessStatusCode)
            {
                if (response.Content.Headers.ContentType?.MediaType == "application/json")
                {
                    TokenExchangeError? error = await response.Content.ReadFromJsonAsync<TokenExchangeError>(cancellationToken.Value);
                    result.OAuthError = error?.Error;
                }
                return result;
            }

            TokenExchangeResponse? token = await response.Content.ReadFromJsonAsync<TokenExchangeResponse>(cancellationToken.Value);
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

            result.Token = await response.Content.ReadFromJsonAsync<StorageSignature>(cancellationToken.Value);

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
