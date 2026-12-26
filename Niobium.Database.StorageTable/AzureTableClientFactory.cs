using System.Collections.Concurrent;
using Azure.Data.Tables;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Niobium.Identity;

namespace Niobium.Database.StorageTable
{
    internal sealed class AzureTableClientFactory(IOptions<StorageTableOptions> options, IConfiguration configuration, Lazy<IAuthenticator> authenticator, AzureTableClientFactory.ConfiguredClients cache) : IAzureTableClientFactory
    {

        public bool ReportSemanticFailures { get; } = options.Value.ReportSemanticFailures;

        public bool GuaranteesSingleAttemptWrites => ReportSemanticFailures;

        public async Task<TableServiceClient> CreateClientAsync(IEnumerable<DatabasePermissions> permissions, string table, string? partition = null, CancellationToken cancellationToken = default)
        {
            DatabasePermissions[] requested = [.. permissions];
            bool singleAttempt = ReportSemanticFailures && requested.Any(permission => permission != DatabasePermissions.Query);
            if (!String.IsNullOrWhiteSpace(options.Value.FullyQualifiedDomainName)
                || !String.IsNullOrWhiteSpace(configuration[Constants.DefaultTableServiceUriSetting]))
            {
                return await this.CreateClientAsync(singleAttempt, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            IEnumerable<ResourcePermission> resourcePermissions = await authenticator.Value.GetResourcePermissionsAsync(cancellationToken) ?? [];
            ResourcePermission permission = resourcePermissions.FirstOrDefault(p =>
                p.Type == ResourceType.AzureStorageTable
                && p.Partition == table
                && requested.All(m => p.Entitlements.Contains(m.ToString().ToUpperInvariant()))
                && (partition == null || p.Scope == null || partition.StartsWith(p.Scope)))
                ?? throw new ApplicationException(InternalError.Forbidden);
            string sasUri = await authenticator.Value.RetrieveResourceTokenAsync(ResourceType.AzureStorageTable, table, partition: partition ?? permission.Scope, cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Uri endpoint = new($"https://{permission.Resource}/{table}?{sasUri}");
            return new TableServiceClient(endpoint, options: BuildClientOptions(options.Value, singleAttempt));
        }

        private Task<TableServiceClient> CreateClientAsync(bool singleAttempt, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StorageTableOptions configured = options.Value;
            string fqdn = (!String.IsNullOrWhiteSpace(configured.FullyQualifiedDomainName) ? configured.FullyQualifiedDomainName : configuration[Constants.DefaultTableServiceUriSetting])
                ?? throw new ApplicationException(InternalError.InternalServerError, "Fully qualified domain name is not specified");
            if (!Uri.TryCreate(fqdn, UriKind.Absolute, out Uri? endpointUri)
                && !Uri.TryCreate($"https://{fqdn}", UriKind.Absolute, out endpointUri))
                throw new ApplicationException(InternalError.InternalServerError, "Invalid table service URI");

            return Task.FromResult(cache.Get(endpointUri, configuration[Constants.ManagedIdentitySetting], configured, singleAttempt));
        }

        internal sealed class ConfiguredClients
        {
            private readonly ConcurrentDictionary<ClientKey, Lazy<TableServiceClient>> clients = new();
            private sealed record ClientKey(Uri Endpoint, string? ClientId, bool Interactive,
                int MaxRetries, TimeSpan MaxDelay, TimeSpan? IdleTimeout);

            public TableServiceClient Get(Uri endpoint, string? clientId, StorageTableOptions configured, bool singleAttempt = false)
            {
                ClientKey key = new(endpoint, clientId, configured.EnableInteractiveIdentity,
                    singleAttempt ? 0 : configured.MaxRetries, configured.MaxDelay, configured.ConnectionIdleTimeout);
                return clients.GetOrAdd(key, static key => new Lazy<TableServiceClient>(() =>
                {
                    DefaultAzureCredentialOptions credentialOptions = new()
                    {
                        ExcludeInteractiveBrowserCredential = !key.Interactive,
                    };
                    if (!String.IsNullOrWhiteSpace(key.ClientId))
                        credentialOptions.ManagedIdentityClientId = key.ClientId;
                    TableClientOptions sdkOptions = new();
                    sdkOptions.Retry.MaxDelay = key.MaxDelay;
                    sdkOptions.Retry.MaxRetries = key.MaxRetries;
                    if (key.IdleTimeout.HasValue)
                        sdkOptions.Retry.NetworkTimeout = key.IdleTimeout.Value;
                    return new TableServiceClient(key.Endpoint, new DefaultAzureCredential(credentialOptions), sdkOptions);
                })).Value;
            }
        }

        private static TableClientOptions BuildClientOptions(StorageTableOptions options, bool singleAttempt)
        {
            TableClientOptions opt = new();
            opt.Retry.MaxDelay = options.MaxDelay;
            opt.Retry.MaxRetries = singleAttempt ? 0 : options.MaxRetries;
            if (options.ConnectionIdleTimeout.HasValue)
            {
                opt.Retry.NetworkTimeout = options.ConnectionIdleTimeout.Value;
            }

            return opt;
        }
    }
}