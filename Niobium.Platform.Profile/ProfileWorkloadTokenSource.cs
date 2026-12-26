using Azure.Core;
using Azure.Identity;
using Niobium.Profile;

namespace Niobium.Platform.Profile;

/// <summary>
/// One immutable workload authority and credential per configured service container.
/// Azure credential instances own their internal token cache; no cross-container static token.
/// </summary>
internal sealed class ProfileWorkloadTokenSource
{
    private readonly Uri host;
    private readonly string? resource;
    private readonly TokenCredential credential;

    internal ProfileWorkloadTokenSource(ProfileOptions options, TokenCredential? credential = null)
    {
        host = new Uri(options.ProfileServiceHost, UriKind.Absolute);
        resource = options.ProfileAppID;
        this.credential = credential ?? new DefaultAzureCredential(new DefaultAzureCredentialOptions
        {
            ExcludeInteractiveBrowserCredential = !options.TestMode,
            ManagedIdentityClientId = options.WorkloadIdentityClientId,
        });
    }

    internal async Task<string> GetAsync(Uri? authority, string? configuredResource, CancellationToken cancellationToken)
    {
        if (authority != host || !String.Equals(configuredResource, resource, StringComparison.Ordinal)
            || String.IsNullOrWhiteSpace(resource))
            throw new ApplicationException(InternalError.Forbidden, "The Profile workload authority is not configured.");
        try
        {
            AccessToken token = await credential.GetTokenAsync(new TokenRequestContext([$"api://{resource}/.default"]), cancellationToken);
            if (String.IsNullOrWhiteSpace(token.Token))
                throw new ApplicationException(InternalError.ServiceUnavailable);
            return token.Token;
        }
        catch (AuthenticationFailedException)
        {
            // Do not leak credential diagnostics across the Profile application boundary.
            throw new ApplicationException(InternalError.ServiceUnavailable);
        }
    }
}
