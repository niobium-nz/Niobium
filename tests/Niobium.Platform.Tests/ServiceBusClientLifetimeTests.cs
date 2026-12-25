using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Niobium.Identity;
using Niobium.Messaging;
using Niobium.Messaging.ServiceBus;
using System.Security.Claims;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class ServiceBusClientLifetimeTests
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
    public async Task ActualHostRegistrationsDoNotShareBusProviderCaches()
    {
        ServiceCollection Create()
        {
            ServiceCollection services = new();
            services.AddSingleton(Config());
            services.AddSingleton(new Lazy<IAuthenticator>(() => throw new InvalidOperationException("Delegated authentication not expected.")));
            Niobium.Messaging.ServiceBus.DependencyModule.AddMessaging(services, options: o => o.FullyQualifiedNamespace = "fixture.servicebus.windows.net");
            return services;
        }
        await using ServiceProvider one = Create().BuildServiceProvider();
        await using ServiceProvider two = Create().BuildServiceProvider();
        var bus1 = one.GetRequiredService<AuthenticationBasedQueueFactory>();
        var bus2 = one.GetRequiredService<AuthenticationBasedQueueFactory>();
        var bus3 = two.GetRequiredService<AuthenticationBasedQueueFactory>();
        await using var sender1 = await bus1.CreateSenderAsync([MessagingPermissions.Add], "fixture");
        await using var sender2 = await bus2.CreateSenderAsync([MessagingPermissions.Add], "fixture");
        await using var sender3 = await bus3.CreateSenderAsync([MessagingPermissions.Add], "fixture");
        Assert.AreSame(sender1.Link, sender2.Link);
        Assert.AreNotSame(sender1.Link, sender3.Link);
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
