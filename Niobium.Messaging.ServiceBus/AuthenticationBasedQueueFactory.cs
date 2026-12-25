using Azure;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Niobium.Identity;

namespace Niobium.Messaging.ServiceBus
{
    internal sealed class AuthenticationBasedQueueFactory(
        Lazy<IAuthenticator> authenticator,
        IConfiguration config,
        IOptions<ServiceBusOptions> options,
        AuthenticationBasedQueueFactory.ConfiguredClients cache)
    {
        public ServiceBusOptions Configuration
        {
            get => field ?? options.Value;
            set
            {
                if (value != null)
                    field = value;
            }
        }

        public async Task<ClientLease<ServiceBusReceiver>> CreateReceiverAsync(IEnumerable<MessagingPermissions> permissions, string name, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ConfiguredBinding? binding = GetConfiguredBinding();
            if (binding != null)
                return new(cache.Receiver(binding, name));

            ServiceBusClient client = await CreateDelegatedClientAsync(permissions, name, cancellationToken);
            try { return new(client.CreateReceiver(name), client); }
            catch { await client.DisposeAsync(); throw; }
        }

        public async Task<ClientLease<ServiceBusSender>> CreateSenderAsync(IEnumerable<MessagingPermissions> permissions, string name, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ConfiguredBinding? binding = GetConfiguredBinding();
            if (binding != null)
                return new(cache.Sender(binding, name));

            ServiceBusClient client = await CreateDelegatedClientAsync(permissions, name, cancellationToken);
            try { return new(client.CreateSender(name), client); }
            catch { await client.DisposeAsync(); throw; }
        }

        private ConfiguredBinding? GetConfiguredBinding()
        {
            ServiceBusOptions configured = Configuration;
            string? fqdn = configured.FullyQualifiedNamespace ?? config[Constants.DefaultServiceBusFQDNSetting];
            return String.IsNullOrWhiteSpace(fqdn) ? null : new ConfiguredBinding(fqdn, config[Constants.ManagedIdentitySetting],
                configured.EnableInteractiveIdentity, configured.UseWebSocket, configured.MaxRetries,
                configured.MaxDelay, configured.ConnectionIdleTimeout);
        }

        private async Task<ServiceBusClient> CreateDelegatedClientAsync(IEnumerable<MessagingPermissions> permissions, string name, CancellationToken cancellationToken)
        {
            // Delegated credentials have no process-wide cache. Obtain current permissions
            // and token for this operation, even if the logical queue name is unchanged.
            ServiceBusClientOptions sdkOptions = CreateOptions(Configuration.UseWebSocket, Configuration.MaxRetries,
                Configuration.MaxDelay, Configuration.ConnectionIdleTimeout);
            ResourcePermission[] resourcePermissions = [.. await authenticator.Value.GetResourcePermissionsAsync(cancellationToken)];
            ResourcePermission permission = resourcePermissions.FirstOrDefault(p =>
                    p.Type == ResourceType.AzureServiceBus
                    && permissions.All(m => p.Entitlements.Contains(m.ToString().ToUpperInvariant()))
                    && p.Partition != null
                    && name.StartsWith(p.Partition))
                ?? throw new ApplicationException(InternalError.Forbidden);
            string token = await authenticator.Value.RetrieveResourceTokenAsync(ResourceType.AzureServiceBus, permission.Resource,
                partition: name, cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return new ServiceBusClient(permission.Resource, new AzureSasCredential($"SharedAccessSignature {token}"), sdkOptions);
        }

        internal sealed record ConfiguredBinding(string Namespace, string? ClientId, bool Interactive, bool WebSocket,
            int MaxRetries, TimeSpan MaxDelay, TimeSpan? IdleTimeout);

        // Stable workload identity clients and links are shared only within this DI host,
        // keyed by their immutable effective configuration, never by queue name alone.
        internal sealed class ConfiguredClients : IAsyncDisposable
        {
            private sealed class Connection(ConfiguredBinding binding)
            {
                public ServiceBusClient Client { get; } = new(binding.Namespace,
                    BuildCredential(binding), CreateOptions(binding.WebSocket, binding.MaxRetries, binding.MaxDelay, binding.IdleTimeout));

                private static DefaultAzureCredential BuildCredential(ConfiguredBinding binding)
                {
                    DefaultAzureCredentialOptions credentialOptions = new() { ExcludeInteractiveBrowserCredential = !binding.Interactive };
                    if (!String.IsNullOrWhiteSpace(binding.ClientId))
                        credentialOptions.ManagedIdentityClientId = binding.ClientId;
                    return new(credentialOptions);
                }

                public Dictionary<string, ServiceBusReceiver> Receivers { get; } = [];
                public Dictionary<string, ServiceBusSender> Senders { get; } = [];
            }

            private readonly object gate = new();
            private readonly Dictionary<ConfiguredBinding, Connection> connections = [];
            private bool disposed;

            private Connection Resolve(ConfiguredBinding binding)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (!connections.TryGetValue(binding, out Connection? connection))
                    connections.Add(binding, connection = new(binding));
                return connection;
            }

            public ServiceBusSender Sender(ConfiguredBinding binding, string name)
            {
                lock (gate)
                {
                    Connection connection = Resolve(binding);
                    if (!connection.Senders.TryGetValue(name, out ServiceBusSender? sender))
                        connection.Senders.Add(name, sender = connection.Client.CreateSender(name));
                    return sender;
                }
            }

            public ServiceBusReceiver Receiver(ConfiguredBinding binding, string name)
            {
                lock (gate)
                {
                    Connection connection = Resolve(binding);
                    if (!connection.Receivers.TryGetValue(name, out ServiceBusReceiver? receiver))
                        connection.Receivers.Add(name, receiver = connection.Client.CreateReceiver(name));
                    return receiver;
                }
            }

            public async ValueTask DisposeAsync()
            {
                Connection[] snapshot;
                lock (gate)
                {
                    if (disposed)
                        return;
                    disposed = true;
                    snapshot = [.. connections.Values];
                    connections.Clear();
                }
                await Task.WhenAll(snapshot.Select(c => c.Client.DisposeAsync().AsTask()));
            }
        }

        // Configured links are host-owned; delegated links and connections are
        // operation-owned. No delegated credential is retained by a host cache.
        internal sealed class ClientLease<T>(T link, ServiceBusClient? ownedClient = null) : IAsyncDisposable where T : IAsyncDisposable
        {
            private ServiceBusClient? client = ownedClient;
            public T Link { get; } = link;

            public async ValueTask DisposeAsync()
            {
                ServiceBusClient? owned = Interlocked.Exchange(ref client, null);
                if (owned == null)
                    return;
                try { await Link.DisposeAsync(); }
                finally { await owned.DisposeAsync(); }
            }
        }

        private static ServiceBusClientOptions CreateOptions(bool webSocket, int maxRetries, TimeSpan maxDelay, TimeSpan? idleTimeout)
        {
            ServiceBusClientOptions result = new()
            {
                TransportType = webSocket ? ServiceBusTransportType.AmqpWebSockets : ServiceBusTransportType.AmqpTcp,
                RetryOptions = new ServiceBusRetryOptions
                {
                    Mode = ServiceBusRetryMode.Exponential,
                    MaxDelay = maxDelay,
                    MaxRetries = maxRetries,
                }
            };

            if (idleTimeout.HasValue)
                result.ConnectionIdleTimeout = idleTimeout.Value;

            return result;
        }
    }
}
