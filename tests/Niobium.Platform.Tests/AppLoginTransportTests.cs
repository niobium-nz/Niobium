using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Niobium.Channel.Identity;
using Niobium.Identity;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class AppLoginTransportTests
{
    private const string Origin = "https://identity.example.invalid";
    private static readonly IdentityAssertionOptions App = new(Guid.NewGuid(), Origin, "/legacy-only");
    private static readonly AppLoginRequest Username = AppLoginRequest.Create(AppLoginEntry.Username("invented", "fictional"));
    private static readonly AppLoginRequest Delivery = AppLoginRequest.Create(AppLoginEntry.EmailDelivery("invented@example.invalid"));

    private static Task<ClaimsPrincipal> UnexpectedParser(string value, string audience, CancellationToken token) =>
        throw new AssertFailedException("Response must not reach the assertion parser.");

    private sealed class Fixture(Func<HttpResponseMessage> reply) : DelegatingHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(reply());
        }
    }

    private sealed class FinalizeHeaders(Action callback) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            callback();
            return Task.CompletedTask;
        }

        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    private static HttpResponseMessage Reply(HttpStatusCode status)
    {
        HttpResponseMessage response = new(status);
        response.Headers.CacheControl = new() { NoStore = true };
        if (status == HttpStatusCode.OK)
            response.Headers.TryAddWithoutValidation("Authorization", "Bearer fictional.assertion");
        return response;
    }

    [TestMethod]
    public async Task InvalidSelectionsAndAmbiguousBearerInputFailBeforeDispatch()
    {
        using Fixture fixture = new(() => Reply(HttpStatusCode.NoContent));
        using HttpClient http = new(fixture);
        Assert.ThrowsExactly<ArgumentNullException>(() => new AppLoginClient(http, App, null!));
        Assert.ThrowsExactly<ArgumentException>(() => new AppLoginClient(http, App with { IDTokenHost = Origin + "/other" }, UnexpectedParser));
        AppLoginClient client = new(http, App, UnexpectedParser);
        foreach (string value in new[] { "", " ", "Bearer candidate", "=foo", "a=b", "é", "two,values", "a\r\nb", new string('x', 8193) })
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.ValidateBearerAsync(value));
        using CancellationTokenSource canceled = new();
        canceled.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => client.ValidateBearerAsync("fictional", canceled.Token));
        foreach (string field in new[] { "Authorization", Niobium.Identity.Constants.IDTokenHeaderKey, "Host", "Cookie", "Transfer-Encoding" })
        {
            http.DefaultRequestHeaders.TryAddWithoutValidation(field, "fixture");
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => client.ValidateBearerAsync("fixture"));
            http.DefaultRequestHeaders.Remove(field);
        }
        Assert.AreEqual(0, fixture.Calls);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.OK)]
    [DataRow(HttpStatusCode.NoContent)]
    public async Task ContradictorySuccessOrIncompleteEvidenceCannotYieldAnyCredential(HttpStatusCode status)
    {
        Action<HttpResponseMessage>[] defects =
        [
            r => r.Headers.CacheControl = null,
            r => r.Headers.CacheControl = new() { NoCache = true },
            r => r.Content = new ByteArrayContent([1]),
            r => r.Content = new ByteArrayContent(new byte[2048]),
            r => r.Content.Headers.ContentLength = 1,
            r => r.Content.Headers.TryAddWithoutValidation("Content-Length", ["0", "0"]),
            r => r.Content.Headers.ContentEncoding.Add("gzip"),
            r => r.Headers.TryAddWithoutValidation("Transfer-Encoding", "gzip"),
            r => { r.Headers.TransferEncodingChunked = true; r.Content.Headers.ContentLength = 0; },
            r => r.Headers.TryAddWithoutValidation("Authorization", "Bearer duplicate"),
            r => r.Content = new FinalizeHeaders(() => r.TrailingHeaders.TryAddWithoutValidation("Authorization", "Bearer late")),
            r => r.Content = new FinalizeHeaders(() => r.TrailingHeaders.TryAddWithoutValidation(Niobium.Identity.Constants.IDTokenHeaderKey, "late")),
            r => r.Content = new FinalizeHeaders(() => { r.Headers.Remove("Authorization"); r.Headers.TryAddWithoutValidation("Authorization", "Bearer replaced"); }),
        ];
        foreach (var defect in defects)
        {
            using Fixture fixture = new(() =>
            {
                HttpResponseMessage response = Reply(status);
                defect(response);
                return response;
            });
            using HttpClient http = new(fixture);
            AppLoginClient client = new(http, App, UnexpectedParser);
            AppLoginResponse result = status == HttpStatusCode.OK
                ? await client.AuthenticateAsync(Username)
                : await client.ValidateBearerAsync("fictional");
            Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, result.Outcome);
            Assert.IsNull(result.AssertionResponse);
            Assert.AreEqual(1, fixture.Calls);
        }
    }

    [TestMethod]
    public async Task SelectionAndNoStoreAlsoApplyToPromptsAndValidation()
    {
        foreach ((HttpStatusCode status, string method, AppLoginRequest request, AppLoginOutcome expected) in new[]
        {
            (HttpStatusCode.Accepted, "email", Delivery, AppLoginOutcome.DeliveryAccepted),
            (HttpStatusCode.Forbidden, "authenticator", Username, AppLoginOutcome.AuthenticatorPrompt),
        })
        {
            bool noStore = true;
            using Fixture fixture = new(() =>
            {
                var reply = Reply(status);
                reply.Headers.CacheControl!.NoStore = noStore;
                reply.Content = new StringContent($"{{\"method\":\"{method}\"}}", Encoding.UTF8, "application/json");
                return reply;
            });
            using HttpClient http = new(fixture);
            AppLoginClient client = new(http, App, UnexpectedParser);
            Assert.AreEqual(expected, (await client.AuthenticateAsync(request)).Outcome);
            noStore = false;
            Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, (await client.AuthenticateAsync(request)).Outcome);
            Assert.AreEqual(2, fixture.Calls);
        }

        using Fixture wrong = new(() => Reply(HttpStatusCode.OK));
        using HttpClient transport = new(wrong);
        var response = await new AppLoginClient(transport, App, UnexpectedParser).ValidateBearerAsync("fixture");
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, response.Outcome);
        Assert.IsNull(response.AssertionResponse);
    }

    [TestMethod]
    public async Task ValidatorFailuresAreSanitizedAndCallerCancellationTakesPrecedence()
    {
        using Fixture fixture = new(() => Reply(HttpStatusCode.OK));
        using HttpClient http = new(fixture);
        using CancellationTokenSource canceled = new();
        bool cancel = false;
        AppLoginClient client = new(http, App, (value, _, _) =>
        {
            if (cancel)
                canceled.Cancel();
            throw new InvalidOperationException(value);
        });
        InvalidDataException failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.AuthenticateAsync(Username));
        Assert.IsNull(failure.InnerException);
        Assert.IsFalse(failure.Message.Contains("fictional", StringComparison.Ordinal));
        cancel = true;
        OperationCanceledException stopped = await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => client.AuthenticateAsync(Username, canceled.Token));
        Assert.AreEqual(canceled.Token, stopped.CancellationToken);
        Assert.IsNull(stopped.InnerException);
        Assert.AreEqual(2, fixture.Calls);
    }

    [TestMethod]
    public async Task DeadlineIncludesAnUnresponsiveValidator()
    {
        using Fixture fixture = new(() => Reply(HttpStatusCode.OK));
        using HttpClient http = new(fixture) { Timeout = TimeSpan.FromMilliseconds(350) };
        TaskCompletionSource<ClaimsPrincipal> validation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AppLoginClient client = new(http, App, (_, _, _) => validation.Task);
        OperationCanceledException expired = await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => client.AuthenticateAsync(Username).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.IsTrue(expired.CancellationToken.IsCancellationRequested);
        validation.TrySetCanceled();
        Assert.AreEqual(1, fixture.Calls);
    }

    [TestMethod]
    public async Task UnauthenticatedOrMismatchedPrincipalCannotQualifyAResponse()
    {
        Claim user = new(ClaimTypes.Sid, Guid.NewGuid().ToString("D"));
        Claim group = new(ClaimTypes.GroupSid, App.App.ToString("D"));
        foreach (ClaimsPrincipal principal in new ClaimsPrincipal[]
        {
            new(new ClaimsIdentity([user, group])),
            new(new ClaimsIdentity([user], "fixture")),
            new(new ClaimsIdentity([group], "fixture")),
            new(new ClaimsIdentity([user, group, group], "fixture")),
            new(new ClaimsIdentity([user, user, group], "fixture")),
            new(new ClaimsIdentity([user, new Claim(ClaimTypes.GroupSid, Guid.NewGuid().ToString("D"))], "fixture")),
            new([new ClaimsIdentity("fixture"), new ClaimsIdentity([user, group])]),
        })
        {
            using Fixture fixture = new(() => Reply(HttpStatusCode.OK));
            using HttpClient http = new(fixture);
            AppLoginClient client = new(http, App, (_, _, _) => Task.FromResult(principal));
            var result = await client.AuthenticateAsync(Username);
            Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, result.Outcome);
            Assert.IsNull(result.AssertionResponse);
        }
    }

    [TestMethod]
    public async Task Per_request_app_selection_reuses_the_credential_policy_on_the_existing_client()
    {
        IServiceCollection services = Microsoft.Extensions.Hosting.Host.CreateEmptyApplicationBuilder(null).Services;
        services.AddServiceDiscovery();
        services.AddPlatform();
        const string name = "registered-apps";
        using Fixture fixture = new(() => Reply(HttpStatusCode.TooManyRequests));
        services.AddHttpClient(name, http => http.BaseAddress = new Uri(Origin))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { MaxResponseHeadersLength = 16 })
            .ConfigureAppLoginTransport()
            .AddHttpMessageHandler(() => fixture);
        await using ServiceProvider host = services.BuildServiceProvider();
        Assert.IsNull(host.GetService<IAppLoginClient>());
        using HttpClient http = host.GetRequiredService<IHttpClientFactory>().CreateClient(name);
        Assert.AreEqual(new Uri(Origin), http.BaseAddress);
        foreach (Guid app in new[] { App.App, Guid.NewGuid() })
        {
            AppLoginClient client = new(http, App with { App = app }, UnexpectedParser);
            AppLoginResponse result = await client.AuthenticateAsync(Delivery);
            Assert.AreEqual(AppLoginOutcome.Throttled, result.Outcome);
        }
        Assert.AreEqual(2, fixture.Calls);
        HttpMessageHandler handler = host.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(name);
        while (handler is DelegatingHandler wrapper)
        {
            Assert.IsFalse(wrapper.GetType().Name.Contains("Logging", StringComparison.Ordinal));
            handler = wrapper.InnerHandler!;
        }
        Assert.IsTrue(handler is SocketsHttpHandler { MaxResponseHeadersLength: 16, AllowAutoRedirect: false, UseCookies: false });
    }

    [TestMethod]
    public async Task ExplicitRegistrationIsPerHostAndUsesTheCredentialPipeline()
    {
        ServiceCollection original = new();
        Niobium.Channel.Identity.DependencyModule.AddIdentity(original, _ => { });
        Assert.IsFalse(original.Any(d => d.ServiceType == typeof(IAppLoginClient) || d.ServiceType == typeof(AppLoginClient)));
        foreach (bool? platformFirst in new bool?[] { null, true, false })
        {
            IServiceCollection services = Microsoft.Extensions.Hosting.Host.CreateEmptyApplicationBuilder(null).Services;
            // AddServiceDefaults supplies endpoint providers before the Platform defaults.
            if (platformFirst.HasValue)
                services.AddServiceDiscovery();
            if (platformFirst == true)
                services.AddPlatform();
            services.AddAppLoginClient((http, _) => new AppLoginClient(http, App, UnexpectedParser));
            services.AddAppLoginClient((_, _) => throw new AssertFailedException("Unexpected second registration."));
            if (platformFirst == false)
                services.AddPlatform();
            bool fail = false;
            using Fixture fixture = new(() => fail ? throw new HttpRequestException("Unconfirmed") : Reply(HttpStatusCode.ServiceUnavailable));
            services.AddHttpClient(nameof(AppLoginClient)).AddHttpMessageHandler(() => fixture);
            services.ConfigureHttpClientDefaults(builder => builder.ConfigureAutoRedirect(true));
            await using ServiceProvider host = services.BuildServiceProvider();
            IAppLoginClient interactive = host.GetRequiredService<IAppLoginClient>();
            AppLoginClient validation = host.GetRequiredService<AppLoginClient>();
            HttpMessageHandler handler = host.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(nameof(AppLoginClient));
            int resilience = 0;
            while (handler is DelegatingHandler wrapper)
            {
                if (wrapper is ResilienceHandler)
                    resilience++;
                Assert.IsFalse(wrapper.GetType().Name.Contains("Logging", StringComparison.Ordinal));
                handler = wrapper.InnerHandler!;
            }
            Assert.AreEqual(1, resilience);
            Assert.IsTrue(handler is SocketsHttpHandler { AllowAutoRedirect: false, UseCookies: false } or HttpClientHandler { AllowAutoRedirect: false, UseCookies: false });
            Assert.AreEqual(AppLoginOutcome.DependencyUnavailable, (await interactive.AuthenticateAsync(Delivery)).Outcome);
            Assert.AreEqual(AppLoginOutcome.DependencyUnavailable, (await validation.ValidateBearerAsync("fixture")).Outcome);
            Assert.AreEqual(2, fixture.Calls);
            fail = true;
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => interactive.AuthenticateAsync(Username));
            Assert.AreEqual(3, fixture.Calls);
        }
    }
}
