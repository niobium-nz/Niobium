using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Niobium.Profile;
using System.Net.Http.Headers;

namespace Niobium.Platform.Profile
{
    internal class ClientTokenProfileService<T> : GenericProfileService<T> where T : class, IProfile
    {
        private readonly IHttpContextAccessor httpContextAccessor;

        public ClientTokenProfileService(IHttpContextAccessor httpContextAccessor, IHttpClientFactory httpClientFactory,
            IOptions<ProfileOptions> options, ILogger<GenericProfileService<T>> logger)
            : base(httpClientFactory, options, logger) => this.httpContextAccessor = httpContextAccessor;

        protected ClientTokenProfileService(IHttpContextAccessor httpContextAccessor, IHttpClientFactory httpClientFactory,
            IOptions<ProfileOptions> options, ILogger<GenericProfileService<T>> logger, AuthoritativeProfileTransport transport)
            : base(httpClientFactory, options, logger, transport) => this.httpContextAccessor = httpContextAccessor;

        protected override Task<HttpClient?> ConfigureHttpClientAsync(HttpClient httpClient, CancellationToken cancellationToken)
        {
            if (httpContextAccessor.HttpContext == null)
            {
                throw new NotSupportedException($"{ProfileEndpoint} requires an HttpContext to be set.");
            }

            if (!httpContextAccessor.HttpContext.Request.TryParseAuthorizationHeader(Identity.Constants.IDTokenHeaderKey, out string inputScheme, out string parameter) || inputScheme != AuthenticationScheme.BearerLoginScheme)
            {
                throw new ApplicationException(Niobium.InternalError.AuthenticationRequired);
            }

            httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthenticationScheme.BearerLoginScheme, parameter);
            return Task.FromResult<HttpClient?>(httpClient);
        }
    }

    internal sealed class AuthoritativeClientTokenProfileService<T>(IHttpContextAccessor httpContextAccessor,
        IHttpClientFactory httpClientFactory, IOptions<ProfileOptions> options, ILogger<GenericProfileService<T>> logger,
        AuthoritativeProfileTransport transport) : ClientTokenProfileService<T>(httpContextAccessor, httpClientFactory, options, logger, transport)
        where T : class, IProfile;
}
