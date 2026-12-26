using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Niobium.Identity;
using Niobium.Profile;
using System.Net.Http.Headers;

namespace Niobium.Channel.Profile
{
    public class ChannelProfileService<T> : GenericProfileService<T> where T : class, IProfile
    {
        private readonly IAuthenticator authenticator;

        // Existing published/legacy constructor remains independent of server-only transport.
        public ChannelProfileService(IAuthenticator authenticator, IHttpClientFactory httpClientFactory,
            IOptions<ProfileOptions> options, ILogger<GenericProfileService<T>> logger)
            : base(httpClientFactory, options, logger)
            => this.authenticator = authenticator;

        protected ChannelProfileService(IAuthenticator authenticator, IHttpClientFactory httpClientFactory,
            IOptions<ProfileOptions> options, ILogger<GenericProfileService<T>> logger,
            AuthoritativeProfileTransport authoritativeTransport)
            : base(httpClientFactory, options, logger, authoritativeTransport)
            => this.authenticator = authenticator;

        protected override async Task<HttpClient?> ConfigureHttpClientAsync(HttpClient httpClient, CancellationToken cancellationToken)
        {
            bool authenticated = await authenticator.GetAuthenticateStatus(cancellationToken);
            if (!authenticated || authenticator.IDToken == null || string.IsNullOrWhiteSpace(authenticator.IDToken.EncodedToken))
            {
                return null;
            }

            httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthenticationScheme.BearerLoginScheme, authenticator.IDToken.EncodedToken);
            return httpClient;
        }
    }

    internal sealed class AuthoritativeChannelProfileService<T>(IAuthenticator authenticator,
        IHttpClientFactory httpClientFactory, IOptions<ProfileOptions> options,
        ILogger<GenericProfileService<T>> logger, AuthoritativeProfileTransport transport)
        : ChannelProfileService<T>(authenticator, httpClientFactory, options, logger, transport)
        where T : class, IProfile;

    // Browser/WASM cannot enforce the dedicated native transport's redirect, credential
    // and retry boundaries. Expose a fail-closed result without constructing that transport.
    internal sealed class BrowserAuthoritativeProfileUnavailable<T> : IAuthoritativeProfileService<T>
        where T : class, IProfile
    {
        public Task<ProfileReadResult<T>> ReadAuthoritativeAsync(Guid tenant, Guid user, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new ProfileReadResult<T>(ProfileOutcome.Unavailable));
        }

        public Task<ProfileOutcome> CreateIfAbsentAsync<TRegistration>(Guid tenant, Guid user, TRegistration registration,
            CancellationToken cancellationToken = default) where TRegistration : class
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(ProfileOutcome.Unavailable);
        }
    }
}
