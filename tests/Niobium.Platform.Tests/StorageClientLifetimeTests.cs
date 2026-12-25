using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Niobium.Database.StorageTable;
using Niobium.File;
using Niobium.File.Blob;
using Niobium.Identity;
using System.Security.Claims;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class StorageClientLifetimeTests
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
    public async Task ActualHostRegistrationsDoNotShareStorageProviderCaches()
    {
        ServiceCollection Create()
        {
            ServiceCollection services = new();
            services.AddSingleton(Config());
            services.AddSingleton(new Lazy<IAuthenticator>(() => throw new InvalidOperationException("Delegated authentication not expected.")));
            Niobium.Database.StorageTable.DependencyModule.AddDatabase(services, o => o.FullyQualifiedDomainName = "https://fixture.table.core.windows.net");
            Niobium.File.Blob.DependencyModule.AddFile(services, o => o.FullyQualifiedDomainName = "https://fixture.blob.core.windows.net");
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
        var blobClient = await one.GetRequiredService<AzureBlobClientFactory>().CreateClientAsync([FilePermissions.Read], "fixture");
        Assert.AreSame(blobClient, await one.GetRequiredService<AzureBlobClientFactory>().CreateClientAsync([FilePermissions.Read], "fixture"));
        Assert.AreNotSame(blobClient, await two.GetRequiredService<AzureBlobClientFactory>().CreateClientAsync([FilePermissions.Read], "fixture"));
    }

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
}
