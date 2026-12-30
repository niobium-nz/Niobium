using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Niobium.Channel.Identity;
using Niobium.Identity;
using PlatformIdentity = Niobium.Platform.Identity;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class QualifiedAppLoginTests
{
    private const string Origin = "https://identity.example.invalid";
    private static readonly Guid App = new("12345678-1234-4234-8234-123456789abc");
    private static readonly IdentityAssertionOptions Selected = new(App, Origin, "/legacy-only");
    private static AppLoginRequest VerifyEmail() =>
        AppLoginRequest.Create(AppLoginEntry.EmailVerification("fictional@example.invalid", "001234"));

    private static IdentityServiceOptions BrowserOptions() => new()
    {
        App = App, IDTokenIssuer = Origin, IDTokenAudience = App.ToString("D"),
        IDTokenHost = Origin, IDTokenEndpoint = "/legacy-only",
        AccessTokenHost = "https://service.example.invalid", AccessTokenEndpoint = "/token",
        ResourceTokenHost = "https://service.example.invalid", ResourceTokenEndpoint = "/rsas",
    };

    // Use the framework's real assertion issuer and validator with disposable test keys.
    internal static ServiceProvider Issuer(string? mismatch = null)
    {
        using RSA signer = RSA.Create(2048);
        using RSA? other = mismatch == "signature" ? RSA.Create(2048) : null;
        string signingKey = signer.ExportPkcs8PrivateKeyPem();
        string verificationKey = (other ?? signer).ExportSubjectPublicKeyInfoPem();
        ServiceCollection services = new();
        PlatformIdentity.DependencyModule.AddIdentity(services, options =>
        {
            options.AccessTokenIssuer = mismatch == "issuer" ? "https://other.example.invalid" : Origin;
            options.IDTokenIssuer = Origin;
            options.IDTokenPrivateKey = signingKey;
            options.IDTokenPublicKey = verificationKey;
        });
        return services.BuildServiceProvider();
    }

    private sealed class IdentityEndpoint(string assertion, bool password = false) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public Func<HttpResponseMessage>? ValidationReply { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            if (request.Method != HttpMethod.Post || request.RequestUri?.AbsoluteUri != $"{Origin}/applications/{App:D}/auth" ||
                request.Headers.Contains(Niobium.Identity.Constants.IDTokenHeaderKey))
                return new(HttpStatusCode.BadRequest);

            HttpResponseMessage response;
            if (Calls == 1)
            {
                string expected = password
                    ? """{"logins":[{"loginKind":"username","identity":"fictional","credential":"fixture-password"}]}"""
                    : """{"logins":[{"loginKind":"email","identity":"fictional@example.invalid","credential":"001234"}]}""";
                if (request.Headers.Contains("Authorization") || request.Content?.Headers.ContentType?.MediaType != "application/json")
                    return new(HttpStatusCode.BadRequest);
                string body = await request.Content.ReadAsStringAsync(token);
                if (body != expected)
                    return new(HttpStatusCode.BadRequest);
                response = new(HttpStatusCode.OK);
                response.Headers.TryAddWithoutValidation("Authorization", $"Bearer {assertion}");
            }
            else
            {
                if (Calls != 2 || request.Content is not null ||
                    !request.Headers.NonValidated.TryGetValues("Authorization", out var values) ||
                    values.Count != 1 || values.First() != $"Bearer {assertion}")
                    return new(HttpStatusCode.BadRequest);
                if (ValidationReply != null)
                    return ValidationReply();
                response = new(HttpStatusCode.NoContent);
            }
            response.Headers.CacheControl = new() { NoStore = true };
            return response;
        }
    }

    [TestMethod]
    public async Task Browser_validates_the_original_assertion_with_the_same_registered_app()
    {
        using ServiceProvider issuer = Issuer();
        string assertion = await issuer.GetRequiredService<PlatformIdentity.ITokenBuilder>()
            .BuildAsync(App, Guid.NewGuid().ToKey(), audience: App.ToString("D"));
        using IdentityEndpoint endpoint = new(assertion);
        using HttpClient http = new(endpoint);
        IdentityServiceOptions options = BrowserOptions();
        AppLoginClient client = AppLoginClient.CreateWithBearerValidation(http, options);
        options.App = Guid.NewGuid();
        options.IDTokenAudience = options.App.ToString("D");
        options.IDTokenHost = options.IDTokenIssuer = "https://other.example.invalid";

        AppLoginResponse result = await client.AuthenticateAsync(VerifyEmail());
        Assert.AreEqual(2, endpoint.Calls);
        Assert.AreEqual(AppLoginOutcome.InteractiveAssertionVerified, result.Outcome);
        Assert.AreEqual(HttpStatusCode.OK, result.StatusCode);
        Assert.IsTrue(string.Equals(assertion, result.AssertionResponse?.Token, StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("rejected")]
    [DataRow("cacheable")]
    [DataRow("body")]
    [DataRow("replacement")]
    public async Task Browser_requires_a_complete_tokenless_validation_before_releasing_the_original(string defect)
    {
        using ServiceProvider issuer = Issuer();
        string assertion = await issuer.GetRequiredService<PlatformIdentity.ITokenBuilder>()
            .BuildAsync(App, Guid.NewGuid().ToKey(), audience: App.ToString("D"));
        using IdentityEndpoint endpoint = new(assertion)
        {
            ValidationReply = () =>
            {
                HttpResponseMessage response = new(defect == "rejected" ? HttpStatusCode.Unauthorized : HttpStatusCode.NoContent);
                response.Headers.CacheControl = new() { NoStore = defect != "cacheable" };
                if (defect == "body")
                    response.Content = new StringContent("unexpected");
                if (defect == "replacement")
                    response.Headers.TryAddWithoutValidation("Authorization", "Bearer replacement");
                return response;
            }
        };
        using HttpClient http = new(endpoint);
        AppLoginClient client = AppLoginClient.CreateWithBearerValidation(http, BrowserOptions());

        AppLoginResponse result = await client.AuthenticateAsync(VerifyEmail());
        Assert.AreEqual(2, endpoint.Calls);
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, result.Outcome);
        Assert.IsNull(result.AssertionResponse);
    }

    [TestMethod]
    public async Task Interrupted_browser_validation_never_repeats_the_credential_and_preserves_caller_cancellation()
    {
        using ServiceProvider issuer = Issuer();
        string assertion = await issuer.GetRequiredService<PlatformIdentity.ITokenBuilder>()
            .BuildAsync(App, Guid.NewGuid().ToKey(), audience: App.ToString("D"));
        foreach (bool cancel in new[] { false, true })
        {
            using CancellationTokenSource caller = new();
            using IdentityEndpoint endpoint = new(assertion)
            {
                ValidationReply = () =>
                {
                    if (cancel)
                        caller.Cancel();
                    throw new HttpRequestException("unconfirmed fixture response");
                }
            };
            using HttpClient http = new(endpoint);
            AppLoginClient client = AppLoginClient.CreateWithBearerValidation(http, BrowserOptions());
            if (cancel)
            {
                OperationCanceledException stopped = await Assert.ThrowsExactlyAsync<OperationCanceledException>(
                    () => client.AuthenticateAsync(VerifyEmail(), caller.Token));
                Assert.AreEqual(caller.Token, stopped.CancellationToken);
            }
            else
            {
                InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(
                    () => client.AuthenticateAsync(VerifyEmail(), caller.Token));
                Assert.IsNull(error.InnerException);
                Assert.IsFalse(error.Message.Contains("fixture", StringComparison.Ordinal));
            }
            Assert.AreEqual(2, endpoint.Calls);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Signed_login_returns_an_isolated_snapshot_and_bodyless_validation_never_renews_it(bool password)
    {
        using ServiceProvider issuer = Issuer();
        string assertion = await issuer.GetRequiredService<PlatformIdentity.ITokenBuilder>()
            .BuildAsync(App, Guid.NewGuid().ToKey(), audience: App.ToString("D"));
        using IdentityEndpoint endpoint = new(assertion, password);
        using HttpClient http = new(endpoint);
        AppLoginClient client = new(http, Selected, issuer.GetRequiredService<PlatformIdentity.PrincipalParser>().ParseIdentityAssertionAsync);

        AppLoginRequest request = password ? AppLoginRequest.Create(AppLoginEntry.Username("fictional", "fixture-password")) : VerifyEmail();
        AppLoginResponse login = await client.AuthenticateAsync(request);
        Assert.AreEqual(1, endpoint.Calls);
        Assert.AreEqual(HttpStatusCode.OK, login.StatusCode);
        Assert.AreEqual(AppLoginOutcome.InteractiveAssertionVerified, login.Outcome);
        Assert.IsNull(login.RequestedMethod);
        string serialized = System.Text.Json.JsonSerializer.Serialize(login);
        Assert.IsFalse(serialized.Contains(assertion, StringComparison.Ordinal));
        Assert.IsFalse(serialized.Contains(nameof(AppLoginResponse.AssertionResponse), StringComparison.Ordinal));
        AccessTokenResponse? first = login.AssertionResponse;
        Assert.IsNotNull(first);
        Assert.IsTrue(string.Equals(assertion, first.Token, StringComparison.Ordinal));
        first.Token = null;
        first.StatusCode = HttpStatusCode.BadRequest;
        AccessTokenResponse? snapshot = login.AssertionResponse;
        Assert.IsNotNull(snapshot);
        Assert.AreNotSame(first, snapshot);
        Assert.AreEqual(HttpStatusCode.OK, snapshot.StatusCode);
        Assert.IsTrue(string.Equals(assertion, snapshot.Token, StringComparison.Ordinal));

        AppLoginResponse validation = await client.ValidateBearerAsync(snapshot.Token!);
        Assert.AreEqual(2, endpoint.Calls);
        Assert.AreEqual(HttpStatusCode.NoContent, validation.StatusCode);
        Assert.AreEqual(AppLoginOutcome.ExistingBearerValidated, validation.Outcome);
        Assert.IsNull(validation.AssertionResponse);
        Assert.IsNull(validation.RequestedMethod);
    }

    [TestMethod]
    [DataRow("signature")]
    [DataRow("issuer")]
    [DataRow("audience")]
    [DataRow("group")]
    [DataRow("other-app")]
    [DataRow("empty-subject")]
    public async Task Unqualified_signed_response_never_releases_an_assertion(string mismatch)
    {
        using ServiceProvider issuer = Issuer(mismatch);
        Guid otherApp = Guid.NewGuid();
        Guid group = mismatch is "group" or "other-app" ? otherApp : App;
        Guid audience = mismatch is "audience" or "other-app" ? otherApp : App;
        Guid subject = mismatch == "empty-subject" ? Guid.Empty : Guid.NewGuid();
        string assertion = await issuer.GetRequiredService<PlatformIdentity.ITokenBuilder>()
            .BuildAsync(group, subject.ToKey(), audience: audience.ToString("D"));
        using IdentityEndpoint endpoint = new(assertion);
        using HttpClient http = new(endpoint);
        AppLoginClient client = new(http, Selected, issuer.GetRequiredService<PlatformIdentity.PrincipalParser>().ParseIdentityAssertionAsync);

        AppLoginResponse result = await client.AuthenticateAsync(VerifyEmail());
        Assert.AreEqual(1, endpoint.Calls);
        Assert.AreEqual(HttpStatusCode.OK, result.StatusCode);
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, result.Outcome);
        Assert.IsNull(result.AssertionResponse);
        Assert.IsNull(result.RequestedMethod);

        // Signature validation belongs to Identity. Even a positive 204 cannot
        // override the browser's independent issuer, audience and subject checks.
        if (mismatch != "signature")
        {
            using IdentityEndpoint remote = new(assertion);
            using HttpClient browser = new(remote);
            AppLoginClient registered = AppLoginClient.CreateWithBearerValidation(browser, BrowserOptions());
            AppLoginResponse rejected = await registered.AuthenticateAsync(VerifyEmail());
            Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, rejected.Outcome);
            Assert.IsNull(rejected.AssertionResponse);
        }
    }
}
