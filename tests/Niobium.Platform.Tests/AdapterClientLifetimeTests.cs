using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Niobium.Database.StorageTable;
using Niobium.File;
using Niobium.File.Blob;
using Niobium.Identity;
using Niobium.Messaging;
using Niobium.Messaging.ServiceBus;
using System.Security.Claims;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class AdapterClientLifetimeTests
{
    private sealed class FixtureAuthenticator : IAuthenticator
    {
        public Claim[] Claims = [];
        public int Requests;
        public string Token = "";
        public JsonWebToken? IDToken => null;
        public JsonWebToken? AccessToken => null;
        public Task<bool> GetAuthenticateStatus(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<IEnumerable<Claim>?> GetClaimsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IEnumerable<Claim>?>(Claims);
        public Task<LoginResult> LoginAsync(string scheme, string identity, string? credential, bool remember, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task LogoutAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> RetrieveResourceTokenAsync(ResourceType type, string resource, string? partition = null, string? id = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests++;
            return Task.FromResult(Token);
        }
    }

    private static Claim Permission(ResourceType type, string host, string partition, string value)
        => new($"NB-{(int)type}://{host}/{partition}", value);

    private static IConfiguration Config() => new ConfigurationBuilder().Build();

    [TestMethod]
    public async Task ConfiguredStorageUsesHostLocalClientsAndSnapshotKeys()
    {
        StorageTableOptions table = new() { FullyQualifiedDomainName = "https://fixture.table.core.windows.net" };
        StorageBlobOptions blob = new() { FullyQualifiedDomainName = "https://fixture.blob.core.windows.net" };
        var aTableCache = new AzureTableClientFactory.ConfiguredClients();
        var bTableCache = new AzureTableClientFactory.ConfiguredClients();
        var aBlobCache = new AzureBlobClientFactory.ConfiguredClients();
        var bBlobCache = new AzureBlobClientFactory.ConfiguredClients();
        Lazy<IAuthenticator> noAuth = new(() => throw new InvalidOperationException("No delegated auth for workload."));
        AzureTableClientFactory aTable = new(Options.Create(table), Config(), noAuth, aTableCache);
        AzureTableClientFactory bTable = new(Options.Create(table), Config(), noAuth, bTableCache);
        AzureBlobClientFactory aBlob = new(Options.Create(blob), Config(), noAuth, aBlobCache);
        AzureBlobClientFactory bBlob = new(Options.Create(blob), Config(), noAuth, bBlobCache);
        var firstTable = await aTable.CreateClientAsync([DatabasePermissions.Query], "fixture");
        Assert.AreSame(firstTable, await aTable.CreateClientAsync([DatabasePermissions.Query], "fixture"));
        Assert.AreNotSame(firstTable, await bTable.CreateClientAsync([DatabasePermissions.Query], "fixture"));
        var firstBlob = await aBlob.CreateClientAsync([FilePermissions.Read], "fixture");
        Assert.AreSame(firstBlob, await aBlob.CreateClientAsync([FilePermissions.Read], "fixture"));
        Assert.AreNotSame(firstBlob, await bBlob.CreateClientAsync([FilePermissions.Read], "fixture"));
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => Task.Run(() => aBlob.CreateClientAsync([FilePermissions.Read], "fixture"))));
        Assert.IsTrue(concurrent.All(client => ReferenceEquals(client, firstBlob)));
        table.MaxRetries++;
        blob.MaxRetries++;
        Assert.AreNotSame(firstTable, await aTable.CreateClientAsync([DatabasePermissions.Query], "fixture"));
        Assert.AreNotSame(firstBlob, await aBlob.CreateClientAsync([FilePermissions.Read], "fixture"));
    }

    [TestMethod]
    public async Task ActualHostRegistrationsDoNotShareProviderCaches()
    {
        ServiceCollection Create()
        {
            ServiceCollection services = new();
            services.AddSingleton(Config());
            services.AddSingleton(new Lazy<IAuthenticator>(() => throw new InvalidOperationException("Delegated authentication not expected.")));
            Niobium.Database.StorageTable.DependencyModule.AddDatabase(services, o => o.FullyQualifiedDomainName = "https://fixture.table.core.windows.net");
            Niobium.File.Blob.DependencyModule.AddFile(services, o => o.FullyQualifiedDomainName = "https://fixture.blob.core.windows.net");
            Niobium.Messaging.ServiceBus.DependencyModule.AddMessaging(services, options: o => o.FullyQualifiedNamespace = "fixture.servicebus.windows.net");
            return services;
        }

        await using ServiceProvider one = Create().BuildServiceProvider();
        await using ServiceProvider two = Create().BuildServiceProvider();
        IAzureTableClientFactory table1 = one.GetRequiredService<IAzureTableClientFactory>();
        IAzureTableClientFactory table2 = one.GetRequiredService<IAzureTableClientFactory>();
        IAzureTableClientFactory table3 = two.GetRequiredService<IAzureTableClientFactory>();
        var tableClient = await table1.CreateClientAsync([DatabasePermissions.Query], "fixture");
        Assert.AreSame(tableClient, await table2.CreateClientAsync([DatabasePermissions.Query], "fixture"));
        Assert.AreNotSame(tableClient, await table3.CreateClientAsync([DatabasePermissions.Query], "fixture"));
        var bus1 = one.GetRequiredService<AuthenticationBasedQueueFactory>();
        var bus2 = one.GetRequiredService<AuthenticationBasedQueueFactory>();
        var bus3 = two.GetRequiredService<AuthenticationBasedQueueFactory>();
        await using var sender1 = await bus1.CreateSenderAsync([MessagingPermissions.Add], "fixture");
        await using var sender2 = await bus2.CreateSenderAsync([MessagingPermissions.Add], "fixture");
        await using var sender3 = await bus3.CreateSenderAsync([MessagingPermissions.Add], "fixture");
        Assert.AreSame(sender1.Link, sender2.Link);
        Assert.AreNotSame(sender1.Link, sender3.Link);
        var blobClient = await one.GetRequiredService<AzureBlobClientFactory>().CreateClientAsync([FilePermissions.Read], "fixture");
        Assert.AreSame(blobClient, await one.GetRequiredService<AzureBlobClientFactory>().CreateClientAsync([FilePermissions.Read], "fixture"));
        Assert.AreNotSame(blobClient, await two.GetRequiredService<AzureBlobClientFactory>().CreateClientAsync([FilePermissions.Read], "fixture"));
    }

    [TestMethod]
    public async Task DelegatedStorageRechecksPermissionsAndUsesFreshAuthority()
    {
        FixtureAuthenticator auth = new() { Token = "sv=2022-11-02&sig=fixture-one" };
        Lazy<IAuthenticator> lazy = new(() => auth);
        AzureTableClientFactory table = new(Options.Create(new StorageTableOptions()), Config(), lazy, new());
        AzureBlobClientFactory blob = new(Options.Create(new StorageBlobOptions()), Config(), lazy, new());
        auth.Claims = [Permission(ResourceType.AzureStorageTable, "first.table.core.windows.net", "fixture", "QUERY"),
            Permission(ResourceType.AzureStorageBlob, "first.blob.core.windows.net", "fixture", "READ")];
        var firstTable = await table.CreateClientAsync([DatabasePermissions.Query], "fixture");
        var firstBlob = await blob.CreateClientAsync([FilePermissions.Read], "fixture");
        auth.Token = "sv=2022-11-02&sig=fixture-two";
        auth.Claims = [Permission(ResourceType.AzureStorageTable, "second.table.core.windows.net", "fixture", "QUERY"),
            Permission(ResourceType.AzureStorageBlob, "second.blob.core.windows.net", "fixture", "READ")];
        var secondTable = await table.CreateClientAsync([DatabasePermissions.Query], "fixture");
        var secondBlob = await blob.CreateClientAsync([FilePermissions.Read], "fixture");
        Assert.AreNotSame(firstTable, secondTable);
        Assert.AreNotSame(firstBlob, secondBlob);
        Assert.AreEqual("second.table.core.windows.net", secondTable.Uri.Host);
        Assert.AreEqual("second.blob.core.windows.net", secondBlob.Uri.Host);
        Assert.AreEqual(4, auth.Requests);
        auth.Claims = [];
        Assert.AreEqual(InternalError.Forbidden, (await Assert.ThrowsExactlyAsync<ApplicationException>(() => table.CreateClientAsync([DatabasePermissions.Query], "fixture"))).ErrorCode);
        Assert.AreEqual(InternalError.Forbidden, (await Assert.ThrowsExactlyAsync<ApplicationException>(() => blob.CreateClientAsync([FilePermissions.Read], "fixture"))).ErrorCode);
        Assert.AreEqual(4, auth.Requests);
    }

    [TestMethod]
    public async Task ConfiguredBusLinksAreBoundToNamespaceHostAndOptions()
    {
        await using var first = new AuthenticationBasedQueueFactory.ConfiguredClients();
        await using var other = new AuthenticationBasedQueueFactory.ConfiguredClients();
        var binding = new AuthenticationBasedQueueFactory.ConfiguredBinding("fixture.servicebus.windows.net", null, false, false, 4, TimeSpan.FromSeconds(5), null);
        var sender = first.Sender(binding, "fixture");
        Assert.AreSame(sender, first.Sender(binding, "fixture"));
        Assert.AreNotSame(sender, other.Sender(binding, "fixture"));
        Assert.AreNotSame(sender, first.Sender(binding with { MaxRetries = 5 }, "fixture"));
        Assert.AreNotSame(sender, first.Sender(binding with { Namespace = "other.servicebus.windows.net" }, "fixture"));
        Assert.AreEqual("other.servicebus.windows.net", first.Receiver(binding with { Namespace = "other.servicebus.windows.net" }, "fixture").FullyQualifiedNamespace);
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => Task.Run(() => first.Sender(binding, "fixture"))));
        Assert.IsTrue(concurrent.All(link => ReferenceEquals(link, sender)));
        await first.DisposeAsync();
        Assert.ThrowsExactly<ObjectDisposedException>(() => first.Sender(binding, "fixture"));
    }

    [TestMethod]
    public async Task DelegatedBusAuthorizesEachAcquisitionWithoutReusingLinks()
    {
        FixtureAuthenticator auth = new() { Token = "sr=https%3A%2F%2Ffirst.servicebus.windows.net%2Ffixture&sig=dGVzdC1vbmU%3D&se=2000000000&skn=fixture" };
        auth.Claims = [Permission(ResourceType.AzureServiceBus, "first.servicebus.windows.net", "fixture", "ADD")];
        await using var cache = new AuthenticationBasedQueueFactory.ConfiguredClients();
        AuthenticationBasedQueueFactory factory = new(new Lazy<IAuthenticator>(() => auth), Config(), Options.Create(new ServiceBusOptions()), cache);
        await using var first = await factory.CreateSenderAsync([MessagingPermissions.Add], "fixture");
        auth.Token = "sr=https%3A%2F%2Fsecond.servicebus.windows.net%2Ffixture&sig=dGVzdC10d28%3D&se=2000000000&skn=fixture";
        auth.Claims = [Permission(ResourceType.AzureServiceBus, "second.servicebus.windows.net", "fixture", "ADD")];
        await using var second = await factory.CreateSenderAsync([MessagingPermissions.Add], "fixture");
        Assert.AreNotSame(first.Link, second.Link);
        Assert.AreEqual("second.servicebus.windows.net", second.Link.FullyQualifiedNamespace);
        Assert.AreEqual(2, auth.Requests);
        auth.Claims = [];
        Assert.AreEqual(InternalError.Forbidden, (await Assert.ThrowsExactlyAsync<ApplicationException>(() => factory.CreateSenderAsync([MessagingPermissions.Add], "fixture"))).ErrorCode);
        Assert.AreEqual(2, auth.Requests);
        await first.DisposeAsync();
        await first.DisposeAsync();
    }

    [TestMethod]
    public async Task DeliveryReleaseHappensOnceAfterAcknowledgementOrAbandoningHandle()
    {
        int releases = 0, acknowledgements = 0;
        ValueTask Release() { Interlocked.Increment(ref releases); return ValueTask.CompletedTask; }
        MessageDelivery<string> abandoned = new(new MessagingEntry<string>(), _ => { acknowledgements++; return Task.CompletedTask; }, Release);
        await abandoned.DisposeAsync();
        await abandoned.DisposeAsync();
        Assert.AreEqual(1, releases);
        Assert.AreEqual(0, acknowledgements);

        MessageDelivery<string> failed = new(new MessagingEntry<string>(), _ => throw new IOException("fixture"), Release);
        await Assert.ThrowsExactlyAsync<IOException>(() => failed.AcknowledgeAsync());
        await failed.DisposeAsync();
        Assert.AreEqual(2, releases);

        TaskCompletionSource<bool> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        MessageDelivery<string> inFlight = new(new MessagingEntry<string>(), async _ => { started.SetResult(true); await finish.Task; }, Release);
        Task ack = inFlight.AcknowledgeAsync();
        await started.Task;
        await inFlight.DisposeAsync();
        Assert.AreEqual(2, releases);
        finish.SetResult(true);
        await ack;
        Assert.AreEqual(3, releases);
    }
}
