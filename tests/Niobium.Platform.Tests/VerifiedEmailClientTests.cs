using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Niobium.Channel.Identity;
using Niobium.Identity;

namespace Niobium.Platform.Tests
{
    [TestClass]
    public sealed class VerifiedEmailClientTests
    {
        private const string Mail = "person@EXAMPLE.invalid";
        private static readonly Guid App = Guid.Parse("538dc958-666a-4bfb-981a-03f25c659323");
        private static readonly Guid Challenge = Guid.Parse("7ee30328-326a-49a4-899f-f1ca03d91fd5");

        private static IdentityServiceOptions Config() => new()
        {
            App = App,
            IDTokenHost = "https://identity.example.invalid", IDTokenEndpoint = "/auth",
            AccessTokenHost = "https://service.example.invalid", AccessTokenEndpoint = "/token",
            AccessTokenAudience = "service-internal",
            TokenExchangeResource = "https://service.example.invalid", TokenExchangeClientId = "public-client",
            TokenExchangeApplicationHeader = "X-Registered-App",
            ResourceTokenHost = "https://service.example.invalid", ResourceTokenEndpoint = "/rsas",
        };

        [TestMethod]
        public async Task Challenge_and_redemption_use_current_identity_contract_and_preserve_mail_spelling()
        {
            int calls = 0;
            using Handler handler = new(async request =>
            {
                calls++;
                Assert.AreEqual(HttpMethod.Post, request.Method);
                if (calls == 1)
                {
                    Assert.AreEqual($"https://identity.example.invalid/applications/{App:D}/email-challenges", request.RequestUri?.AbsoluteUri);
                    Assert.IsNull(request.Headers.Authorization);
                    Assert.AreEqual("application/json", request.Content?.Headers.ContentType?.MediaType);
                    Assert.AreEqual("{\"email\":\"person@EXAMPLE.invalid\"}", await request.Content!.ReadAsStringAsync());
                    return new HttpResponseMessage(HttpStatusCode.Accepted)
                    {
                        Content = JsonContent.Create(new { challengeId = Challenge }),
                    };
                }
                Assert.AreEqual("https://identity.example.invalid/auth", request.RequestUri?.AbsoluteUri);
                Assert.AreEqual("Basic", request.Headers.Authorization?.Scheme);
                Assert.AreEqual($"{App:D}|{Mail}:EMAIL:{Challenge:N}:00010203",
                    Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization!.Parameter!)));
                HttpResponseMessage response = new(HttpStatusCode.OK);
                response.Headers.TryAddWithoutValidation("Authorization", "Bearer synthetic-assertion");
                return response;
            });
            using HttpClient http = new(handler);
            IdentityService service = new(http, Options.Create(Config()), NullLogger<IdentityService>.Instance);
            EmailChallengeResponse challenge = await service.RequestEmailChallengeAsync(Mail);
            Assert.AreEqual(HttpStatusCode.Accepted, challenge.StatusCode);
            Assert.AreEqual(Challenge, challenge.ChallengeId);
            AccessTokenResponse result = await service.RequestVerifiedEmailTokenAsync(Mail, Challenge, "00010203");
            Assert.AreEqual("synthetic-assertion", result.Token);
            Assert.AreEqual(2, calls);
        }

        [TestMethod]
        [DataRow(HttpStatusCode.TooManyRequests)]
        [DataRow(HttpStatusCode.ServiceUnavailable)]
        [DataRow(HttpStatusCode.BadRequest)]
        public async Task Failed_challenge_never_returns_a_challenge_id(HttpStatusCode status)
        {
            using Handler handler = new(_ => Task.FromResult(new HttpResponseMessage(status) { Content = JsonContent.Create(new { challengeId = Challenge }) }));
            using HttpClient http = new(handler);
            IdentityService service = new(http, Options.Create(Config()), NullLogger<IdentityService>.Instance);
            EmailChallengeResponse result = await service.RequestEmailChallengeAsync(Mail);
            Assert.IsNull(result.ChallengeId);
            Assert.AreEqual(status, result.StatusCode);
        }

        [TestMethod]
        [DataRow("123456")]
        [DataRow("123456789")]
        [DataRow("1234567x")]
        [DataRow("１２３４５６７８")]
        public async Task Invalid_code_is_never_transmitted(string code)
        {
            using Handler handler = new(_ => throw new InvalidOperationException("No request expected."));
            using HttpClient http = new(handler);
            IdentityService service = new(http, Options.Create(Config()), NullLogger<IdentityService>.Instance);
            _ = await Assert.ThrowsExactlyAsync<ArgumentException>(() => service.RequestVerifiedEmailTokenAsync(Mail, Challenge, code));
        }

        [TestMethod]
        [DataRow("non200")]
        [DataRow("duplicate")]
        [DataRow("wrong-scheme")]
        [DataRow("missing")]
        public async Task Ambiguous_or_failed_redemption_never_yields_an_assertion(string variant)
        {
            using Handler handler = new(_ =>
            {
                HttpResponseMessage response = new(variant == "non200" ? HttpStatusCode.Forbidden : HttpStatusCode.OK);
                if (variant == "duplicate")
                    response.Headers.TryAddWithoutValidation("Authorization", ["Bearer first", "Bearer second"]);
                else if (variant == "wrong-scheme")
                    response.Headers.TryAddWithoutValidation("Authorization", "Basic not-an-assertion");
                else if (variant == "non200")
                    response.Headers.TryAddWithoutValidation("Authorization", "Bearer not-success");
                return Task.FromResult(response);
            });
            using HttpClient http = new(handler);
            IdentityService service = new(http, Options.Create(Config()), NullLogger<IdentityService>.Instance);
            AccessTokenResponse result = await service.RequestVerifiedEmailTokenAsync(Mail, Challenge, "00010203");
            Assert.IsNull(result.Token);
        }

        [TestMethod]
        public async Task Complete_login_reuses_assertion_after_registration_required_without_persisting_pending_grants()
        {
            Guid user = Guid.NewGuid();
            string assertion = Token(user);
            string access = Token(user);
            int exchanges = 0;
            using Handler handler = new(async request =>
            {
                Assert.AreEqual(HttpMethod.Post, request.Method);
                Assert.AreEqual("https://service.example.invalid/token", request.RequestUri?.AbsoluteUri);
                Assert.AreEqual(App.ToString("D"), request.Headers.GetValues("X-Registered-App").Single());
                Assert.IsNull(request.Headers.Authorization);
                string form = await request.Content!.ReadAsStringAsync();
                Assert.Contains("resource=https%3A%2F%2Fservice.example.invalid", form);
                Assert.Contains($"subject_token={assertion}", form);
                exchanges++;
                if (exchanges == 1)
                    return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new TokenExchangeError { Error = "registration_required" }) };
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new TokenExchangeResponse
                    {
                        AccessToken = access, IssuedTokenType = TokenExchangeProtocol.AccessTokenType,
                        TokenType = "Bearer", ExpiresIn = 300,
                    }),
                };
            });
            using HttpClient http = new(handler);
            IOptions<IdentityServiceOptions> options = Options.Create(Config());
            IdentityService service = new(http, options, NullLogger<IdentityService>.Instance);
            await using LocalAuthenticator authenticator = new(options, service);
            LoginResult refused = await authenticator.CompleteLoginAsync(assertion, remember: true);
            Assert.IsFalse(refused.IsSuccess);
            Assert.AreEqual("registration_required", refused.OAuthError);
            Assert.IsNull(authenticator.IDToken);
            Assert.IsNull(authenticator.AccessToken);
            Assert.IsNull(authenticator.StoredIDToken);
            Assert.IsNull(authenticator.StoredToken);

            LoginResult accepted = await authenticator.CompleteLoginAsync(assertion, remember: false);
            Assert.IsTrue(accepted.IsSuccess);
            Assert.AreEqual(assertion, authenticator.IDToken?.EncodedToken);
            Assert.AreEqual(access, authenticator.AccessToken?.EncodedToken);
            Assert.AreEqual(2, exchanges);
            await authenticator.LogoutAsync();
            Assert.IsNull(authenticator.IDToken);
            Assert.IsNull(authenticator.AccessToken);
            Assert.IsFalse(await authenticator.GetAuthenticateStatus());
        }

        [TestMethod]
        public async Task Resource_signature_wire_shape_is_preserved_by_generated_json_metadata()
        {
            using Handler handler = new(request =>
            {
                Assert.AreEqual(HttpMethod.Get, request.Method);
                Assert.AreEqual("Bearer", request.Headers.Authorization?.Scheme);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"signature\":\"fixture\",\"control\":{\"permission\":1,\"resource\":\"Invoice\",\"startPartitionKey\":\"owner\",\"endPartitionKey\":\"owner\"},\"expiry\":2000000000}", Encoding.UTF8, "application/json"),
                });
            });
            using HttpClient http = new(handler);
            IdentityService service = new(http, Options.Create(Config()), NullLogger<IdentityService>.Instance);
            ResourceTokenResponse response = await service.RequestResourceTokenAsync("synthetic", ResourceType.AzureStorageTable, "Invoice", "owner", null, CancellationToken.None);
            Assert.IsNotNull(response.Token);
            Assert.AreEqual("fixture", response.Token.Signature);
            Assert.AreEqual("Invoice", response.Token.Control.Resource);
            Assert.AreEqual(1, response.Token.Control.Permission);
            Assert.AreEqual("owner", response.Token.Control.StartPartitionKey);
            Assert.AreEqual(2000000000L, response.Token.Expiry);
        }

        private static string Token(Guid user) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "synthetic", Audience = App.ToString("D"),
            Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = new Dictionary<string, object> { ["sub"] = user.ToString("D") },
            SigningCredentials = new(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(new string('s', 64))), SecurityAlgorithms.HmacSha256),
        });

        private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> callback) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => callback(request);
        }

        private sealed class LocalAuthenticator(IOptions<IdentityServiceOptions> options, IdentityService service)
            : DefaultAuthenticator(options, service, new Lazy<IEnumerable<IDomainEventHandler<IAuthenticator>>>(() => []))
        {
            public string? StoredIDToken { get; private set; }
            public string? StoredToken { get; private set; }
            protected override Task<string?> GetSavedIDTokenAsync() => Task.FromResult(StoredIDToken);
            protected override Task SaveIDTokenAsync(string? token) { StoredIDToken = token; return Task.CompletedTask; }
            protected override Task<string?> GetSavedAccessTokenAsync() => Task.FromResult(StoredToken);
            protected override Task SaveAccessTokenAsync(string? token) { StoredToken = token; return Task.CompletedTask; }
        }
    }
}
