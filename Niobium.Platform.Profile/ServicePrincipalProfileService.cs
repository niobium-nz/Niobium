using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Niobium.Profile;
using System.Net.Http.Headers;

namespace Niobium.Platform.Profile;

internal class ServicePrincipalProfileService<T> : GenericProfileService<T> where T : class, IProfile
{
    private readonly ProfileWorkloadTokenSource tokens;

    public ServicePrincipalProfileService(IHttpClientFactory httpClientFactory, IOptions<ProfileOptions> options,
        ILogger<GenericProfileService<T>> logger, ProfileWorkloadTokenSource tokens)
        : base(httpClientFactory, options, logger) => this.tokens = tokens;

    protected ServicePrincipalProfileService(IHttpClientFactory httpClientFactory, IOptions<ProfileOptions> options,
        ILogger<GenericProfileService<T>> logger, ProfileWorkloadTokenSource tokens, AuthoritativeProfileTransport transport)
        : base(httpClientFactory, options, logger, transport) => this.tokens = tokens;

    protected override async Task<HttpClient?> ConfigureHttpClientAsync(HttpClient httpClient, CancellationToken cancellationToken)
    {
        string token = await tokens.GetAsync(httpClient.BaseAddress, Options.Value.ProfileAppID, cancellationToken);
        httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthenticationScheme.BearerLoginScheme, token);
        return httpClient;
    }
}

internal sealed class AuthoritativeServicePrincipalProfileService<T>(IHttpClientFactory httpClientFactory,
    IOptions<ProfileOptions> options, ILogger<GenericProfileService<T>> logger, ProfileWorkloadTokenSource tokens,
    AuthoritativeProfileTransport transport) : ServicePrincipalProfileService<T>(httpClientFactory, options, logger, tokens, transport)
    where T : class, IProfile;
