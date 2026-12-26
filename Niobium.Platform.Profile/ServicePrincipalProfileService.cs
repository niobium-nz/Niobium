using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Niobium.Profile;
using System.Net.Http.Headers;

namespace Niobium.Platform.Profile;

internal sealed class ServicePrincipalProfileService<T>(
    IHttpClientFactory httpClientFactory,
    IOptions<ProfileOptions> options,
    ILogger<GenericProfileService<T>> logger,
    ProfileWorkloadTokenSource tokens,
    AuthoritativeProfileTransport authoritativeTransport)
        : GenericProfileService<T>(httpClientFactory, options, logger, authoritativeTransport) where T : class, IProfile
{
    protected override async Task<HttpClient?> ConfigureHttpClientAsync(HttpClient httpClient, CancellationToken cancellationToken)
    {
        string token = await tokens.GetAsync(httpClient.BaseAddress, Options.Value.ProfileAppID, cancellationToken);
        httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthenticationScheme.BearerLoginScheme, token);
        return httpClient;
    }
}
