using Azure.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Niobium.Platform.Profile;
using Niobium.Profile;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class AuthoritativeProfileTests
{
    private static readonly Guid tenant = Guid.Parse("ca837d29-ff7b-42b8-86a2-ad13994675a4");
    private static readonly Guid subject = Guid.Parse("ce98a0f7-a29d-4ece-91ed-0d4030127481");

    [TestMethod]
    public async Task AuthoritativeReadDistinguishesMissingFromUnavailableAndChecksExactIdentity()
    {
        FixtureHandler handler = new();
        FixtureService service = Create(handler);
        handler.Response = () => new HttpResponseMessage(HttpStatusCode.NotFound);
        Assert.AreEqual(ProfileOutcome.Unavailable, (await service.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        handler.Response = () =>
        {
            HttpResponseMessage response = new(HttpStatusCode.NotFound);
            response.Headers.Add("Niobium-Profile", "missing");
            return response;
        };
        Assert.AreEqual(ProfileOutcome.Missing, (await service.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        handler.Response = () => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new FixtureProfile { PartitionKey = tenant, RowKey = subject, Name = "synthetic" }));
        ProfileReadResult<FixtureProfile> found = await service.ReadAuthoritativeAsync(tenant, subject);
        Assert.AreEqual(ProfileOutcome.Found, found.Outcome);
        Assert.AreEqual("synthetic", found.Profile!.Name);
        handler.Response = () => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new FixtureProfile { PartitionKey = tenant, RowKey = Guid.NewGuid() }));
        Assert.AreEqual(ProfileOutcome.InvalidResponse, (await service.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        handler.Response = () => Json(HttpStatusCode.OK, $$$"""{"partitionKey":"{{{tenant}}}","PartitionKey":"{{{tenant}}}","rowKey":"{{{subject}}}"}""");
        Assert.AreEqual(ProfileOutcome.InvalidResponse, (await service.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        Assert.AreEqual(5, handler.Requests);
        Assert.IsTrue(handler.SawNoStore);
        Assert.AreEqual("/profile/" + tenant.ToString("D") + "/" + subject.ToString("D"), handler.LastUri!.AbsolutePath);
    }

    [TestMethod]
    public async Task OversizedMalformedAndUnexpectedContentAreNotAuthoritativeAbsence()
    {
        FixtureHandler handler = new();
        FixtureService service = Create(handler);
        handler.Response = () => Json(HttpStatusCode.OK, new string('x', 1024 * 1024 + 1));
        Assert.AreEqual(ProfileOutcome.InvalidResponse, (await service.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        handler.Response = () => Json(HttpStatusCode.OK, "{");
        Assert.AreEqual(ProfileOutcome.InvalidResponse, (await service.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        handler.Response = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("fixture") };
        Assert.AreEqual(ProfileOutcome.InvalidResponse, (await service.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        handler.Response = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        Assert.AreEqual(ProfileOutcome.Unavailable, (await service.ReadAuthoritativeAsync(tenant, subject)).Outcome);
    }

    [TestMethod]
    public async Task ConditionalCreateUsesOneAttemptAndReturnsOnlyConfirmedReceipt()
    {
        FixtureHandler handler = new();
        FixtureService service = Create(handler);
        handler.Response = () => new HttpResponseMessage(HttpStatusCode.Created);
        Assert.AreEqual(ProfileOutcome.Created, await service.CreateIfAbsentAsync(tenant, subject, new { Name = "synthetic" }));
        handler.Response = () => new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
        Assert.AreEqual(ProfileOutcome.Conflict, await service.CreateIfAbsentAsync(tenant, subject, new { Name = "synthetic" }));
        handler.Response = () => new HttpResponseMessage(HttpStatusCode.OK);
        Assert.AreEqual(ProfileOutcome.Uncertain, await service.CreateIfAbsentAsync(tenant, subject, new { Name = "synthetic" }));
        handler.Response = () => throw new HttpRequestException("synthetic lost response");
        Assert.AreEqual(ProfileOutcome.Uncertain, await service.CreateIfAbsentAsync(tenant, subject, new { Name = "synthetic" }));
        Assert.IsTrue(handler.SawConditional);
        Assert.IsTrue(handler.SawNoStore);
        Assert.AreEqual(4, handler.Requests);
    }

    [TestMethod]
    public async Task ConditionalCreateRejectsPayloadIdentitySubstitutionBeforeSending()
    {
        FixtureHandler handler = new() { Response = () => new HttpResponseMessage(HttpStatusCode.Created) };
        FixtureService service = Create(handler);
        Assert.AreEqual(ProfileOutcome.Rejected, await service.CreateIfAbsentAsync(tenant, subject,
            new { partitionKey = Guid.NewGuid(), rowKey = subject }));
        Assert.AreEqual(0, handler.Requests);
    }

    [TestMethod]
    public async Task ConcurrentConditionalRequestsReturnOnlyOneCreationReceipt()
    {
        ConcurrentCreateHandler handler = new();
        ProfileOptions options = OptionsFor("profile.fixture.invalid", "fixture-resource");
        FixtureService service = new(new FixtureFactory(handler, new Uri(options.ProfileServiceHost)),
            Microsoft.Extensions.Options.Options.Create(options));
        Task<ProfileOutcome>[] operations = [.. Enumerable.Range(0, 12).Select(i =>
            service.CreateIfAbsentAsync(tenant, subject, new { Name = $"synthetic-{i}" }))];
        ProfileOutcome[] results = await Task.WhenAll(operations);
        Assert.AreEqual(1, results.Count(r => r == ProfileOutcome.Created));
        Assert.AreEqual(11, results.Count(r => r == ProfileOutcome.Conflict));
        Assert.AreEqual(12, handler.Requests);
    }

    [TestMethod]
    public void AuthoritativeHandlerDisablesRedirectCookieAndInheritedRetries()
    {
        ServiceCollection services = new();
        services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
        Niobium.Profile.DependencyModule.AddProfile(services, options =>
        {
            options.ProfileServiceHost = "https://profile.fixture.invalid";
        }, testMode: true);
        using ServiceProvider provider = services.BuildServiceProvider();
        HttpMessageHandler handler = provider.GetRequiredService<IHttpMessageHandlerFactory>()
            .CreateHandler(Niobium.Profile.Constants.AuthoritativeHttpClientName);
        while (handler is DelegatingHandler chain)
        {
            Assert.IsNotInstanceOfType<ResilienceHandler>(handler);
            handler = chain.InnerHandler!;
        }
        if (handler is SocketsHttpHandler sockets)
        {
            Assert.IsFalse(sockets.AllowAutoRedirect);
            Assert.IsFalse(sockets.UseCookies);
        }
        else
        {
            Assert.IsInstanceOfType<HttpClientHandler>(handler);
            Assert.IsFalse(((HttpClientHandler)handler).AllowAutoRedirect);
            Assert.IsFalse(((HttpClientHandler)handler).UseCookies);
        }
    }

    [TestMethod]
    public async Task CancelledSubmissionIsUncertainAndNoSecondRequestIsIssued()
    {
        using CancellationTokenSource cancellation = new();
        FixtureHandler handler = new()
        {
            Response = () => { cancellation.Cancel(); throw new OperationCanceledException(cancellation.Token); },
        };
        Assert.AreEqual(ProfileOutcome.Uncertain, await Create(handler).CreateIfAbsentAsync(tenant, subject, new { Name = "synthetic" }, cancellation.Token));
        Assert.AreEqual(1, handler.Requests);
    }

    [TestMethod]
    public async Task SeparateWorkloadAuthoritySourcesNeverReuseTokens()
    {
        ProfileOptions a = OptionsFor("a.fixture.invalid", "a-resource");
        ProfileOptions b = OptionsFor("b.fixture.invalid", "b-resource");
        TokenFixture first = new("synthetic-a");
        TokenFixture second = new("synthetic-b");
        ProfileWorkloadTokenSource one = new(a, first);
        ProfileWorkloadTokenSource two = new(b, second);
        Assert.AreEqual("synthetic-a", await one.GetAsync(new Uri(a.ProfileServiceHost), a.ProfileAppID, default));
        Assert.AreEqual("synthetic-b", await two.GetAsync(new Uri(b.ProfileServiceHost), b.ProfileAppID, default));
        CollectionAssert.AreEqual(new[] { "api://a-resource/.default" }, first.Scopes);
        CollectionAssert.AreEqual(new[] { "api://b-resource/.default" }, second.Scopes);
        await Assert.ThrowsExactlyAsync<ApplicationException>(() => one.GetAsync(new Uri(b.ProfileServiceHost), b.ProfileAppID, default));
        await Assert.ThrowsExactlyAsync<ApplicationException>(() => one.GetAsync(new Uri(a.ProfileServiceHost), b.ProfileAppID, default));
        Assert.AreEqual(1, first.Requests);
        Assert.AreEqual(1, second.Requests);
    }

    [TestMethod]
    public async Task ActualHostRegistrationsDoNotShareWorkloadAuthorityAndPreserveLegacyService()
    {
        HostApplicationBuilder Make(string host)
        {
            HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Development" });
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ProfileOptions:ProfileServiceHost"] = "https://" + host,
                ["ProfileOptions:ProfileAppID"] = host,
            });
            Niobium.Platform.Profile.DependencyModule.AddProfile(builder, useServicePrincipalAuthentication: true);
            return builder;
        }
        using IHost one = Make("first.fixture.invalid").Build();
        using IHost two = Make("second.fixture.invalid").Build();
        Assert.AreNotSame(one.Services.GetRequiredService<ProfileWorkloadTokenSource>(), two.Services.GetRequiredService<ProfileWorkloadTokenSource>());
        Assert.IsInstanceOfType<ServicePrincipalProfileService<FixtureProfile>>(one.Services.GetRequiredService<IProfileService<FixtureProfile>>());
        Assert.IsInstanceOfType<ServicePrincipalProfileService<FixtureProfile>>(two.Services.GetRequiredService<IAuthoritativeProfileService<FixtureProfile>>());
        using HttpClient first = one.Services.GetRequiredService<IHttpClientFactory>().CreateClient(Niobium.Profile.Constants.AuthoritativeHttpClientName);
        using HttpClient second = two.Services.GetRequiredService<IHttpClientFactory>().CreateClient(Niobium.Profile.Constants.AuthoritativeHttpClientName);
        Assert.AreEqual("first.fixture.invalid", first.BaseAddress!.Host);
        Assert.AreEqual("second.fixture.invalid", second.BaseAddress!.Host);
        await Task.CompletedTask;
    }

    [TestMethod]
    public async Task InvalidEndpointCannotSelectAnAuthorityOrSendCredentials()
    {
        FixtureHandler handler = new();
        ProfileOptions options = OptionsFor("a.fixture.invalid", "a-resource");
        options.ProfileServiceEndpoint = "//other.fixture.invalid";
        FixtureService service = new(new FixtureFactory(handler, new Uri(options.ProfileServiceHost)), Microsoft.Extensions.Options.Options.Create(options));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.ReadAuthoritativeAsync(tenant, subject));
        Assert.AreEqual(0, handler.Requests);
    }

    private static FixtureService Create(FixtureHandler handler)
    {
        ProfileOptions options = OptionsFor("profile.fixture.invalid", "fixture-resource");
        return new FixtureService(new FixtureFactory(handler, new Uri(options.ProfileServiceHost)), Microsoft.Extensions.Options.Options.Create(options));
    }

    private static ProfileOptions OptionsFor(string host, string resource) => new()
    {
        ProfileServiceHost = "https://" + host,
        ProfileAppID = resource,
        ProfileServiceEndpoint = "/profile",
    };

    private static HttpResponseMessage Json(HttpStatusCode status, string value)
        => new(status) { Content = new StringContent(value, Encoding.UTF8, "application/json") };

    private sealed class FixtureService(IHttpClientFactory factory, IOptions<ProfileOptions> options)
        : GenericProfileService<FixtureProfile>(factory, options, NullLogger<GenericProfileService<FixtureProfile>>.Instance)
    {
        protected override Task<HttpClient?> ConfigureHttpClientAsync(HttpClient httpClient, CancellationToken cancellationToken)
        {
            httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-token");
            return Task.FromResult<HttpClient?>(httpClient);
        }
    }

    private sealed class FixtureFactory(HttpMessageHandler handler, Uri uri) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            Assert.AreEqual(Niobium.Profile.Constants.AuthoritativeHttpClientName, name);
            return new HttpClient(handler, disposeHandler: false) { BaseAddress = uri };
        }
    }

    private sealed class FixtureHandler : HttpMessageHandler
    {
        public Func<HttpResponseMessage> Response { get; set; } = () => new(HttpStatusCode.ServiceUnavailable);
        public int Requests { get; private set; }
        public bool SawConditional { get; private set; }
        public bool SawNoStore { get; private set; }
        public Uri? LastUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            LastUri = request.RequestUri;
            SawNoStore = request.Headers.CacheControl?.NoStore == true;
            SawConditional = request.Headers.IfNoneMatch.Any(item => item == EntityTagHeaderValue.Any);
            Assert.AreEqual("synthetic-token", request.Headers.Authorization?.Parameter);
            return Task.FromResult(Response());
        }
    }

    private sealed class ConcurrentCreateHandler : HttpMessageHandler
    {
        private int requests;
        public int Requests => requests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.IsTrue(request.Headers.IfNoneMatch.Any(item => item == EntityTagHeaderValue.Any));
            int sequence = Interlocked.Increment(ref requests);
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            return new(sequence == 1 ? HttpStatusCode.Created : HttpStatusCode.PreconditionFailed);
        }
    }

    private sealed class TokenFixture(string token) : TokenCredential
    {
        public string[] Scopes { get; private set; } = [];
        public int Requests { get; private set; }
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests++;
            Scopes = requestContext.Scopes;
            return new AccessToken(token, DateTimeOffset.UtcNow.AddHours(1));
        }
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    public sealed class FixtureProfile : IProfile
    {
        public Guid PartitionKey { get; set; }
        public Guid RowKey { get; set; }
        public DateTimeOffset? Timestamp { get; set; }
        public string? ETag { get; set; }
        public string? Name { get; set; }
    }
}
