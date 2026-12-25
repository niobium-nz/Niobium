using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Niobium.Identity;
using static Niobium.Channel.Identity.IdentityCredentialTransport;

namespace Niobium.Channel.Identity
{
    public sealed record VerifiedEmailCredential(string Email, Guid ChallengeId, string Code)
    {
        public override string ToString() => nameof(VerifiedEmailCredential);
    }

    /// <summary>Acquires a verified Identity assertion through the email-specific protocol.</summary>
    public sealed class VerifiedEmailChallengeClient(HttpClient httpClient, IOptions<IdentityServiceOptions> options)
        : IIdentityChallengeClient<string, EmailChallengeResponse, VerifiedEmailCredential>
    {
        public AuthenticationKind Kind => AuthenticationKind.Email;

        /// <summary>Starts a verified-email challenge for the configured logical application.</summary>
        public async Task<EmailChallengeResponse> BeginAsync(string email, CancellationToken cancellationToken = default)
        {
            IdentityServiceOptions configured = options.Value;
            ValidateEmailIdentity(configured.App, email);
            Uri url = SecureEndpoint($"{configured.IDTokenHost.TrimEnd('/')}/applications/{configured.App:D}/email-challenges");
            using HttpRequestMessage request = new(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(new EmailChallengeRequest(email), IdentityClientJsonContext.Default.EmailChallengeRequest),
            };
            ConfigureCredentialRequest(configured, request);
            using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
            if (response.StatusCode != HttpStatusCode.Accepted)
                return new EmailChallengeResponse(response.StatusCode, null) { Error = await ReadFailureCodeAsync(response, cancellationToken) };

            EmailChallengeBody? body = await response.Content.ReadFromJsonAsync(IdentityClientJsonContext.Default.EmailChallengeBody, cancellationToken);
            if (body == null || body.ChallengeId == Guid.Empty)
                throw new InvalidDataException("Invalid email challenge response.");
            return new EmailChallengeResponse(response.StatusCode, body.ChallengeId);
        }

        /// <summary>Redeems one verified-email challenge using the existing Identity Basic assertion envelope.</summary>
        public async Task<AccessTokenResponse> RedeemAsync(VerifiedEmailCredential credential,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(credential);
            (string email, Guid challengeId, string code) = credential;
            IdentityServiceOptions configured = options.Value;
            ValidateEmailIdentity(configured.App, email);
            if (challengeId == Guid.Empty || code == null || code.Length != 8 || !code.All(Char.IsAsciiDigit))
                throw new ArgumentException("A nonempty challenge and eight ASCII digits are required.");

            Uri url = SecureEndpoint($"{configured.IDTokenHost}{configured.IDTokenEndpoint}");
            using HttpRequestMessage request = new(HttpMethod.Post, url);
            string envelope = $"{configured.App:D}|{email}:EMAIL:{challengeId:N}:{code}";
            request.Headers.Authorization = new AuthenticationHeaderValue(AuthenticationScheme.BasicLoginScheme,
                Convert.ToBase64String(Encoding.UTF8.GetBytes(envelope)));
            ConfigureCredentialRequest(configured, request);
            using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
            AccessTokenResponse result = new() { StatusCode = response.StatusCode };
            if (!response.IsSuccessStatusCode)
                result.Error = await ReadFailureCodeAsync(response, cancellationToken);
            if (response.StatusCode == HttpStatusCode.OK
                && response.Headers.TryGetValues(HeaderNames.Authorization, out IEnumerable<string>? values))
            {
                string[] headers = values.ToArray();
                if (headers.Length == 1 && AuthenticationHeaderValue.TryParse(headers[0], out AuthenticationHeaderValue? bearer)
                    && String.Equals(bearer.Scheme, AuthenticationScheme.BearerLoginScheme, StringComparison.OrdinalIgnoreCase)
                    && !String.IsNullOrWhiteSpace(bearer.Parameter))
                    result.Token = bearer.Parameter;
            }
            return result;
        }

        private static void ValidateEmailIdentity(Guid app, string email)
        {
            if (app == Guid.Empty || String.IsNullOrWhiteSpace(email) || email.Length > 50
                || email.Any(c => !Char.IsAscii(c) || Char.IsWhiteSpace(c) || Char.IsControl(c) || c is '|' or ':'))
                throw new ArgumentException("A registered application and bare ASCII mailbox are required.");
        }

    }
}
