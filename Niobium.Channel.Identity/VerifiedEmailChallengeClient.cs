using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Niobium.Identity;
using static Niobium.Channel.Identity.IdentityCredentialTransport;

namespace Niobium.Channel.Identity
{
    public sealed record VerifiedEmailCredential(string Email, Guid ChallengeId, string Code)
    {
        public override string ToString() => nameof(VerifiedEmailCredential);
    }

    /// <summary>Acquires a verified Identity assertion through the email-specific protocol.</summary>
    public sealed class VerifiedEmailChallengeClient
        : IIdentityChallengeClient<string, EmailChallengeResponse, VerifiedEmailCredential>
    {
        private readonly HttpClient httpClient;
        private readonly IdentityAssertionOptions configured;

        [ActivatorUtilitiesConstructor]
        public VerifiedEmailChallengeClient(HttpClient httpClient, IOptions<IdentityServiceOptions> options)
            : this(httpClient, IdentityAssertionOptions.From(options.Value)) { }

        /// <summary>Creates an assertion-only client for a registered application. The caller
        /// must provide a credential-safe HttpClient that does not redirect credential requests,
        /// log credentials or retry unsafe requests.</summary>
        public VerifiedEmailChallengeClient(HttpClient httpClient, IdentityAssertionOptions options)
        {
            this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            configured = options ?? throw new ArgumentNullException(nameof(options));
        }

        public AuthenticationKind Kind => AuthenticationKind.Email;

        /// <summary>Starts a verified-email challenge for the configured logical application.</summary>
        public async Task<EmailChallengeResponse> BeginAsync(string email, CancellationToken cancellationToken = default)
        {
            ValidateEmailIdentity(configured.App, email);
            Uri url = SecureEndpoint($"{configured.IDTokenHost.TrimEnd('/')}/applications/{configured.App:D}/email-challenges");
            using HttpRequestMessage request = new(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(new EmailChallengeRequest(email), IdentityClientJsonContext.Default.EmailChallengeRequest),
            };
            ConfigureCredentialRequest(configured.ConfigureBrowserCredentialRequest, request);
            using CancellationTokenSource deadline = StartCredentialDeadline(httpClient, cancellationToken);
            using HttpResponseMessage response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode != HttpStatusCode.Accepted)
                return new EmailChallengeResponse(response.StatusCode, null) { Error = await ReadFailureCodeAsync(response, deadline.Token) };

            return new EmailChallengeResponse(response.StatusCode, await ReadChallengeIdAsync(response, deadline.Token));
        }

        private static async Task<Guid> ReadChallengeIdAsync(HttpResponseMessage response, CancellationToken token)
        {
            if (!String.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid email challenge response.");
            try
            {
                await response.Content.LoadIntoBufferAsync(1024, token);
                using Stream stream = await response.Content.ReadAsStreamAsync(token);
                using JsonDocument document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var fields = document.RootElement.EnumerateObject();
                    if (fields.MoveNext() && fields.Current.NameEquals("challengeId")
                        && fields.Current.Value.ValueKind == JsonValueKind.String
                        && fields.Current.Value.TryGetGuid(out Guid challenge) && challenge != Guid.Empty
                        && !fields.MoveNext())
                        return challenge;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
            {
                throw new InvalidDataException("Invalid email challenge response.");
            }
            throw new InvalidDataException("Invalid email challenge response.");
        }

        /// <summary>Redeems one verified-email challenge using the existing Identity Basic assertion envelope.</summary>
        public async Task<AccessTokenResponse> RedeemAsync(VerifiedEmailCredential credential,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(credential);
            (string email, Guid challengeId, string code) = credential;
            ValidateEmailIdentity(configured.App, email);
            if (challengeId == Guid.Empty || code == null || code.Length != 8 || !code.All(Char.IsAsciiDigit))
                throw new ArgumentException("A nonempty challenge and eight ASCII digits are required.");

            string envelope = $"{configured.App:D}|{email}:EMAIL:{challengeId:N}:{code}";
            return await RequestAssertionAsync(httpClient, configured, envelope, cancellationToken);
        }

        private static void ValidateEmailIdentity(Guid app, string email)
        {
            if (app == Guid.Empty || String.IsNullOrWhiteSpace(email) || email.Length > 50
                || email.Any(c => !Char.IsAscii(c) || Char.IsWhiteSpace(c) || Char.IsControl(c) || c is '|' or ':'))
                throw new ArgumentException("A registered application and bare ASCII mailbox are required.");
        }

    }
}
