using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Niobium.Identity;
using static Niobium.Channel.Identity.IdentityCredentialTransport;

namespace Niobium.Channel.Identity
{
    public sealed record PasswordIdentityCredential(string Account, string Password)
    {
        public override string ToString() => nameof(PasswordIdentityCredential);
    }

    /// <summary>Standalone Identity's explicit POST Basic PIN method. Selection and
    /// application/account authorization remain the host's responsibility.</summary>
    public sealed class PasswordIdentityAssertionClient
        : IIdentityAssertionClient<PasswordIdentityCredential>
    {
        private readonly HttpClient httpClient;
        private readonly IdentityAssertionOptions configured;

        [ActivatorUtilitiesConstructor]
        public PasswordIdentityAssertionClient(HttpClient httpClient, IOptions<IdentityServiceOptions> options)
            : this(httpClient, IdentityAssertionOptions.From(options.Value)) { }

        /// <summary>Creates an assertion-only client for a registered application. The caller
        /// must provide a credential-safe HttpClient that does not redirect credential requests,
        /// log credentials or retry unsafe requests.</summary>
        public PasswordIdentityAssertionClient(HttpClient httpClient, IdentityAssertionOptions options)
        {
            this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            configured = options ?? throw new ArgumentNullException(nameof(options));
        }

        public Task<AccessTokenResponse> AuthenticateAsync(PasswordIdentityCredential credential,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(credential);
            if (configured.App == Guid.Empty || String.IsNullOrWhiteSpace(credential.Account)
                || credential.Account.Any(c => Char.IsControl(c) || c is '|' or ':')
                || String.IsNullOrEmpty(credential.Password) || credential.Password.Any(Char.IsControl))
                throw new ArgumentException("A registered application and valid account/password are required.");

            string envelope = IdentityHelper.BuildIdentity(configured.App, credential.Account) + ":PIN:" + credential.Password;
            return RequestAssertionAsync(httpClient, configured, envelope, cancellationToken);
        }
    }
}
