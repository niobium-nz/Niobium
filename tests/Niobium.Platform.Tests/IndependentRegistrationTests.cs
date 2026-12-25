using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Niobium.Channel.Identity;
using Niobium.Platform.Identity;
using ChannelOptions = Niobium.Channel.Identity.IdentityServiceOptions;
using ServerOptions = Niobium.Platform.Identity.IdentityServiceOptions;

namespace Niobium.Platform.Tests
{
    [TestClass]
    public sealed class IndependentRegistrationTests
    {
        private static void ConfigureClient(ChannelOptions options, Guid app, string host)
        {
            options.App = app;
            options.IDTokenHost = host;
            options.IDTokenEndpoint = "/auth";
            options.AccessTokenHost = host;
            options.AccessTokenEndpoint = "/token";
            options.ResourceTokenHost = host;
            options.ResourceTokenEndpoint = "/resource";
        }

        [TestMethod]
        public async Task EachClientCollectionHasItsOwnOptionsAndServices()
        {
            ServiceCollection first = new();
            ServiceCollection second = new();
            Guid appA = Guid.NewGuid();
            Guid appB = Guid.NewGuid();
            Niobium.Channel.Identity.DependencyModule.AddIdentity(first, options => ConfigureClient(options, appA, "https://one.example.invalid"), testMode: true);
            Niobium.Channel.Identity.DependencyModule.AddIdentity(second, options => ConfigureClient(options, appB, "https://two.example.invalid"), testMode: true);
            int count = first.Count;
            Niobium.Channel.Identity.DependencyModule.AddIdentity(first, options => ConfigureClient(options, appB, "https://wrong.example.invalid"), testMode: true);
            Assert.AreEqual(count, first.Count);
            Assert.AreEqual(count, second.Count);
            await using ServiceProvider a = first.BuildServiceProvider();
            await using ServiceProvider b = second.BuildServiceProvider();
            Assert.AreEqual(appA, a.GetRequiredService<IOptions<ChannelOptions>>().Value.App);
            Assert.AreEqual(appB, b.GetRequiredService<IOptions<ChannelOptions>>().Value.App);
            Assert.AreEqual("https://one.example.invalid", a.GetRequiredService<IOptions<ChannelOptions>>().Value.IDTokenHost);
            Assert.AreEqual("https://two.example.invalid", b.GetRequiredService<IOptions<ChannelOptions>>().Value.IDTokenHost);
            Assert.IsNotNull(a.GetRequiredService<IdentityService>());
            Assert.IsNotNull(b.GetRequiredService<IdentityService>());
        }

        [TestMethod]
        public async Task EachServerCollectionHasItsOwnOptionsAndMiddleware()
        {
            ServiceCollection first = new();
            ServiceCollection second = new();
            void Configure(ServerOptions options, string role)
            {
                options.DefaultRole = role;
                options.IDTokenPublicKey = "synthetic-key";
                options.AccessTokenSecret = "synthetic-secret";
            }
            Niobium.Platform.Identity.DependencyModule.AddIdentity(second, options => Configure(options, "second"));
            Niobium.Platform.Identity.DependencyModule.AddIdentity(first, options => Configure(options, "first"));
            int count = first.Count;
            Niobium.Platform.Identity.DependencyModule.AddIdentity(first, options => Configure(options, "unexpected"));
            Assert.AreEqual(count, first.Count);
            Assert.AreEqual(count, second.Count);
            await using ServiceProvider a = first.BuildServiceProvider();
            await using ServiceProvider b = second.BuildServiceProvider();
            Assert.AreEqual("first", a.GetRequiredService<IOptions<ServerOptions>>().Value.DefaultRole);
            Assert.AreEqual("second", b.GetRequiredService<IOptions<ServerOptions>>().Value.DefaultRole);
            Assert.IsNotNull(a.GetRequiredService<PrincipalParser>());
            Assert.IsNotNull(b.GetRequiredService<PrincipalParser>());
            Assert.IsNull(typeof(ServerOptions).GetProperty("Instance", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public));
        }

        private sealed class MiddlewareRecorder(object owner, List<Type> entries) : IMiddlewareHost
        {
            public object RegistrationIdentity => owner;
            public void UseMiddleware<TMiddleware>() where TMiddleware : IMiddleware => entries.Add(typeof(TMiddleware));
        }

        [TestMethod]
        public void MiddlewareRegistrationUsesUnderlyingHostInsteadOfProcessOrWrapper()
        {
            object first = new();
            object second = new();
            List<Type> a = [];
            List<Type> b = [];
            Niobium.Platform.Identity.DependencyModule.UsePlatformIdentity(new MiddlewareRecorder(first, a));
            Niobium.Platform.Identity.DependencyModule.UsePlatformIdentity(new MiddlewareRecorder(second, b));
            Niobium.Platform.Identity.DependencyModule.UsePlatformIdentity(new MiddlewareRecorder(first, a));
            Assert.HasCount(4, a);
            CollectionAssert.AreEqual(a, b);
            Assert.AreEqual(4, a.Distinct().Count());

            using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
            ApplicationBuilder builder = new(services);
            Assert.AreSame<object>(builder, builder.ToMiddlewareHost().RegistrationIdentity);
            Assert.AreSame<object>(builder, builder.ToMiddlewareHost().RegistrationIdentity);
        }
    }
}
