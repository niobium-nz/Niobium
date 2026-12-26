using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.IdentityModel.JsonWebTokens;
using Niobium.Channel.Identity;
using Niobium.Identity;
using Polly.Timeout;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class PlatformApiResilienceTests
{
    private const string Endpoint = "https://platform.fixture.invalid/";
    private const string CredentialHost = "https://identity.fixture.invalid";

    // Only a fictional token in an entirely intercepted transport. Neither
    // authentication nor the resilience pipeline may contact a real host.
    private sealed class FictionalAuthenticator : IAuthenticator
    {
        public JsonWebToken IDToken { get; } = new(new JsonWebTokenHandler().CreateToken("{\"sub\":\"fixture-id\"}"));
        public JsonWebToken AccessToken { get; } = new(new JsonWebTokenHandler().CreateToken("{\"sub\":\"fixture-access\"}"));
        public Task<bool> GetAuthenticateStatus(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IEnumerable<Claim>?> GetClaimsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<LoginResult> LoginAsync(string scheme, string identity, string? credential, bool remember, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task LogoutAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> RetrieveResourceTokenAsync(ResourceType type, string resource, string? partition = null, string? id = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class InterceptedTransport(Func<HttpRequestMessage, int, HttpResponseMessage> send) : HttpMessageHandler
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(send(request, Interlocked.Increment(ref calls)));
        }
    }

    private static ServiceProvider CreateHost(InterceptedTransport transport, FictionalAuthenticator authenticator)
    {
        ServiceCollection services = new();
        Niobium.Channel.Identity.DependencyModule.AddIdentity(services, options =>
        {
            options.App = Guid.NewGuid();
            options.IDTokenHost = CredentialHost;
            options.AccessTokenHost = CredentialHost;
            options.ResourceTokenHost = CredentialHost;
            options.PlatformAPIEndpoint = Endpoint;
        });
        services.AddSingleton<IAuthenticator>(authenticator);
        services.AddHttpClient(Niobium.Channel.Identity.Constants.PlatformAPIHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => transport);
        return services.BuildServiceProvider();
    }

    private static HttpClient Client(ServiceProvider services, FictionalAuthenticator authenticator)
    {
        string name = Niobium.Channel.Identity.Constants.PlatformAPIHttpClientName;
        // Exercise the actual standard pipeline, not testMode or an isolated
        // retry predicate detached from the dependency injection registration.
        HttpMessageHandler configured = services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(name);
        bool hasResilience = false;
        while (configured is DelegatingHandler wrapper)
        {
            hasResilience |= wrapper is ResilienceHandler;
            configured = wrapper.InnerHandler!;
        }
        Assert.IsTrue(hasResilience);
        HttpClient client = services.GetRequiredService<IHttpClientFactory>().CreateClient(name);
        Assert.AreEqual(new Uri(Endpoint), client.BaseAddress);
        Assert.IsTrue(client.DefaultRequestHeaders.Accept.Any(v => v.MediaType == "application/json"));
        Assert.AreEqual(authenticator.AccessToken.EncodedToken, client.DefaultRequestHeaders.Authorization!.Parameter);
        Assert.IsTrue(client.DefaultRequestHeaders.TryGetValues(Niobium.Identity.Constants.IDTokenHeaderKey, out var identityHeaders));
        Assert.IsTrue(identityHeaders!.Single().EndsWith(authenticator.IDToken.EncodedToken, StringComparison.Ordinal));
        return client;
    }

    [TestMethod]
    [DataRow("POST")]
    [DataRow("PATCH")]
    [DataRow("PUT")]
    [DataRow("DELETE")]
    [DataRow("CONNECT")]
    public async Task UnsafeNetworkFailureIsDispatchedExactlyOnce(string method)
    {
        FictionalAuthenticator authenticator = new();
        using InterceptedTransport transport = new((request, _) =>
        {
            Assert.AreEqual(method, request.Method.Method);
            Assert.AreEqual(new Uri(Endpoint, UriKind.Absolute), request.RequestUri);
            throw new HttpRequestException("Fictional unconfirmed response.");
        });
        await using ServiceProvider host = CreateHost(transport, authenticator);
        using HttpClient client = Client(host, authenticator);
        using HttpRequestMessage request = new(new HttpMethod(method), Endpoint);
        using CancellationTokenSource bound = new(TimeSpan.FromSeconds(15));
        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => client.SendAsync(request, bound.Token));
        Assert.AreEqual(1, transport.Calls);
    }

    [TestMethod]
    public async Task UnsafeRejectedTimeoutIsNotRetried()
    {
        FictionalAuthenticator authenticator = new();
        using InterceptedTransport transport = new((_, _) => throw new TimeoutRejectedException("Fictional attempt timeout."));
        await using ServiceProvider host = CreateHost(transport, authenticator);
        using HttpClient client = Client(host, authenticator);
        using HttpRequestMessage request = new(HttpMethod.Post, Endpoint);
        using CancellationTokenSource bound = new(TimeSpan.FromSeconds(15));
        await Assert.ThrowsExactlyAsync<TimeoutRejectedException>(() => client.SendAsync(request, bound.Token));
        Assert.AreEqual(1, transport.Calls);
    }

    [TestMethod]
    [DataRow("POST")]
    [DataRow("PATCH")]
    [DataRow("PUT")]
    [DataRow("DELETE")]
    [DataRow("CONNECT")]
    public async Task UnsafeTransientResponseIsReturnedWithoutRetry(string method)
    {
        FictionalAuthenticator authenticator = new();
        using InterceptedTransport transport = new((_, _) =>
        {
            HttpResponseMessage result = new(HttpStatusCode.ServiceUnavailable);
            result.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
            return result;
        });
        await using ServiceProvider host = CreateHost(transport, authenticator);
        using HttpClient client = Client(host, authenticator);
        using HttpRequestMessage request = new(new HttpMethod(method), Endpoint);
        using CancellationTokenSource bound = new(TimeSpan.FromSeconds(15));
        using HttpResponseMessage response = await client.SendAsync(request, bound.Token);
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.AreEqual(1, transport.Calls);
    }

    [TestMethod]
    public async Task SafeGetStillRetriesTransientFailureThroughNamedPipeline()
    {
        FictionalAuthenticator authenticator = new();
        using InterceptedTransport transport = new((request, attempt) =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            if (attempt == 1)
            {
                HttpResponseMessage retryable = new(HttpStatusCode.ServiceUnavailable);
                retryable.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
                return retryable;
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        await using ServiceProvider host = CreateHost(transport, authenticator);
        using HttpClient client = Client(host, authenticator);
        using CancellationTokenSource bound = new(TimeSpan.FromSeconds(15));
        using HttpResponseMessage response = await client.GetAsync(Endpoint, bound.Token);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual(2, transport.Calls);
    }
}
