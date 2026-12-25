using System.Collections.Concurrent;
using Azure.Identity;
using Azure.Storage.Blobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Niobium.Identity;

namespace Niobium.File.Blob
{
    internal sealed class AzureBlobClientFactory(IOptions<StorageBlobOptions> options, IConfiguration configuration, Lazy<IAuthenticator> authenticator, AzureBlobClientFactory.ConfiguredClients cache)
    {

        public async Task<BlobServiceClient> CreateClientAsync(IEnumerable<FilePermissions> permissions, string containerName, CancellationToken cancellationToken = default)
        {
            if (!String.IsNullOrWhiteSpace(options.Value.FullyQualifiedDomainName)
                || !String.IsNullOrWhiteSpace(configuration[Constants.DefaultBlobServiceUriSetting]))
            {
                return await this.CreateClientAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            IEnumerable<ResourcePermission> resourcePermissions = await authenticator.Value.GetResourcePermissionsAsync(cancellationToken) ?? [];
            ResourcePermission permission = resourcePermissions.FirstOrDefault(p =>
                p.Type == ResourceType.AzureStorageBlob
                && permissions.All(m => p.Entitlements.Contains(m.ToString().ToUpperInvariant()))
                && p.Partition != null
                && containerName.StartsWith(p.Partition))
                ?? throw new ApplicationException(InternalError.Forbidden);
            string sas = await authenticator.Value.RetrieveResourceTokenAsync(ResourceType.AzureStorageBlob, permission.Resource, partition: containerName, cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            BlobUriBuilder builder = new(new Uri($"https://{permission.Resource}"))
            {
                Query = sas,
            };
            Uri serviceUri = builder.ToUri();
            return new BlobServiceClient(serviceUri, options: BuildClientOptions(options.Value));
        }

        public Task<BlobServiceClient> CreateClientAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StorageBlobOptions configured = options.Value;
            string fqdn = (!String.IsNullOrWhiteSpace(configured.FullyQualifiedDomainName) ? configured.FullyQualifiedDomainName : configuration[Constants.DefaultBlobServiceUriSetting])
                ?? throw new ApplicationException(InternalError.InternalServerError, "Fully qualified domain name is not specified");
            if (!Uri.TryCreate(fqdn, UriKind.Absolute, out Uri? endpointUri)
                && !Uri.TryCreate($"https://{fqdn}", UriKind.Absolute, out endpointUri))
                throw new ApplicationException(InternalError.InternalServerError, "Invalid blob service URI");

            return Task.FromResult(cache.Get(endpointUri, configuration[Constants.ManagedIdentitySetting], configured));
        }

        internal sealed class ConfiguredClients
        {
            private readonly ConcurrentDictionary<ClientKey, Lazy<BlobServiceClient>> clients = new();
            private sealed record ClientKey(Uri Endpoint, string? ClientId, bool Interactive,
                int MaxRetries, TimeSpan MaxDelay, TimeSpan? IdleTimeout);

            public BlobServiceClient Get(Uri endpoint, string? clientId, StorageBlobOptions configured)
            {
                ClientKey key = new(endpoint, clientId, configured.EnableInteractiveIdentity,
                    configured.MaxRetries, configured.MaxDelay, configured.ConnectionIdleTimeout);
                return clients.GetOrAdd(key, static key => new Lazy<BlobServiceClient>(() =>
                {
                    DefaultAzureCredentialOptions credentialOptions = new()
                    {
                        ExcludeInteractiveBrowserCredential = !key.Interactive,
                    };
                    if (!String.IsNullOrWhiteSpace(key.ClientId))
                        credentialOptions.ManagedIdentityClientId = key.ClientId;
                    BlobClientOptions sdkOptions = new();
                    sdkOptions.Retry.MaxDelay = key.MaxDelay;
                    sdkOptions.Retry.MaxRetries = key.MaxRetries;
                    if (key.IdleTimeout.HasValue)
                        sdkOptions.Retry.NetworkTimeout = key.IdleTimeout.Value;
                    return new BlobServiceClient(key.Endpoint, new DefaultAzureCredential(credentialOptions), sdkOptions);
                })).Value;
            }
        }

        private static BlobClientOptions BuildClientOptions(StorageBlobOptions options)
        {
            BlobClientOptions opt = new();
            opt.Retry.MaxDelay = options.MaxDelay;
            opt.Retry.MaxRetries = options.MaxRetries;
            if (options.ConnectionIdleTimeout.HasValue)
            {
                opt.Retry.NetworkTimeout = options.ConnectionIdleTimeout.Value;
            }

            return opt;
        }
    }
}