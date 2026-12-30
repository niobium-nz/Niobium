using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Niobium.Channel;
using Niobium.Channel.Identity.Blazor;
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
        public async Task Assertion_only_clients_use_immutable_registered_app_configuration_without_exchange_endpoints()
        {
            Guid secondApp = Guid.NewGuid();
            IdentityAssertionOptions first = new(App, "https://identity.example.invalid", "/auth");
            IdentityAssertionOptions second = new(secondApp, "https://other.example.invalid", "/assertion");
            Assert.AreEqual(nameof(IdentityAssertionOptions), first.ToString());
            using Handler handler = new(request =>
            {
                Assert.AreEqual(HttpMethod.Post, request.Method);
                if (request.RequestUri!.Host == "identity.example.invalid")
                {
                    Assert.AreEqual($"/applications/{App:D}/email-challenges", request.RequestUri.AbsolutePath);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)
                    {
                        Content = JsonContent.Create(new { challengeId = Challenge }),
                    });
                }
                Assert.AreEqual("https://other.example.invalid/assertion", request.RequestUri.AbsoluteUri);
                Assert.AreEqual($"{secondApp:D}|person:PIN:fixture", Encoding.UTF8.GetString(
                    Convert.FromBase64String(request.Headers.Authorization!.Parameter!)));
                HttpResponseMessage response = new(HttpStatusCode.OK);
                response.Headers.TryAddWithoutValidation("Authorization", "Bearer synthetic-assertion");
                return Task.FromResult(response);
            });
            using HttpClient http = new(handler);
            var email = new VerifiedEmailChallengeClient(http, first);
            var password = new PasswordIdentityAssertionClient(http, second);
            Assert.AreEqual(Challenge, (await email.BeginAsync(Mail)).ChallengeId);
            Assert.AreEqual("synthetic-assertion", (await password.AuthenticateAsync(new("person", "fixture"))).Token);
        }

        [TestMethod]
        public void Default_identity_DI_resolves_both_typed_credential_clients_using_the_options_snapshot()
        {
            ServiceCollection services = new();
            services.AddIdentity(options =>
            {
                IdentityServiceOptions configured = Config();
                options.App = configured.App;
                options.IDTokenHost = configured.IDTokenHost;
                options.IDTokenEndpoint = configured.IDTokenEndpoint;
                options.AccessTokenHost = configured.AccessTokenHost;
                options.AccessTokenEndpoint = configured.AccessTokenEndpoint;
                options.ResourceTokenHost = configured.ResourceTokenHost;
                options.ResourceTokenEndpoint = configured.ResourceTokenEndpoint;
            }, testMode: true);
            using ServiceProvider provider = services.BuildServiceProvider();
            Assert.IsInstanceOfType<VerifiedEmailChallengeClient>(provider.GetRequiredService<
                IIdentityChallengeClient<string, EmailChallengeResponse, VerifiedEmailCredential>>());
            Assert.IsInstanceOfType<PasswordIdentityAssertionClient>(provider.GetRequiredService<
                IIdentityAssertionClient<PasswordIdentityCredential>>());
        }

        [TestMethod]
        public async Task Challenge_and_redemption_use_current_identity_contract_and_preserve_mail_spelling()
        {
            int calls = 0;
            using Handler handler = new(async request =>
            {
                calls++;
                Assert.AreEqual(HttpMethod.Post, request.Method);
                Assert.IsTrue(request.Headers.CacheControl?.NoStore == true);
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
            IIdentityChallengeClient<string, EmailChallengeResponse, VerifiedEmailCredential> method =
                new VerifiedEmailChallengeClient(http, Options.Create(Config()));
            Assert.AreEqual(AuthenticationKind.Email, method.Kind);
            EmailChallengeResponse challenge = await method.BeginAsync(Mail);
            Assert.AreEqual(HttpStatusCode.Accepted, challenge.StatusCode);
            Assert.AreEqual(Challenge, challenge.ChallengeId);
            AccessTokenResponse result = await method.RedeemAsync(new(Mail, Challenge, "00010203"));
            Assert.AreEqual("synthetic-assertion", result.Token);
            Assert.AreEqual(2, calls);
        }

        [TestMethod]
        [DataRow("duplicate")]
        [DataRow("extra")]
        [DataRow("empty")]
        [DataRow("oversize")]
        [DataRow("wrong-type")]
        public async Task Successful_challenge_requires_a_bounded_exact_json_schema(string variant)
        {
            string valid = $"{{\"challengeId\":\"{Challenge:D}\"}}";
            string body = variant switch
            {
                "duplicate" => $"{{\"challengeId\":\"{Challenge:D}\",\"challengeId\":\"{Challenge:D}\"}}",
                "extra" => valid[..^1] + ",\"extra\":true}",
                "empty" => $"{{\"challengeId\":\"{Guid.Empty:D}\"}}",
                "oversize" => valid + new string(' ', 2048),
                _ => valid,
            };
            using Handler handler = new(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = new StringContent(body, Encoding.UTF8, variant == "wrong-type" ? "text/plain" : "application/json"),
            }));
            using HttpClient http = new(handler);
            IIdentityChallengeClient<string, EmailChallengeResponse, VerifiedEmailCredential> method =
                new VerifiedEmailChallengeClient(http, Options.Create(Config()));
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => method.BeginAsync(Mail));
        }

        [TestMethod]
        public async Task Password_method_uses_existing_post_pin_wire_grammar_without_password_trimming()
        {
            using Handler handler = new(request =>
            {
                Assert.AreEqual(HttpMethod.Post, request.Method);
                Assert.AreEqual("/auth", request.RequestUri!.AbsolutePath);
                Assert.IsTrue(request.Headers.CacheControl?.NoStore == true);
                Assert.AreEqual("Basic", request.Headers.Authorization?.Scheme);
                Assert.AreEqual($"{App:D}|person:PIN:  exact  ", Encoding.UTF8.GetString(
                    Convert.FromBase64String(request.Headers.Authorization!.Parameter!)));
                HttpResponseMessage response = new(HttpStatusCode.OK);
                response.Headers.TryAddWithoutValidation("Authorization", "Bearer synthetic-assertion");
                return Task.FromResult(response);
            });
            using HttpClient http = new(handler);
            IIdentityAssertionClient<PasswordIdentityCredential> method = new PasswordIdentityAssertionClient(http, Options.Create(Config()));
            Assert.AreEqual("synthetic-assertion", (await method.AuthenticateAsync(new(" person ", "  exact  "))).Token);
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
            EmailChallengeResponse result = await new VerifiedEmailChallengeClient(http, Options.Create(Config())).BeginAsync(Mail);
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
            _ = await Assert.ThrowsExactlyAsync<ArgumentException>(() => new VerifiedEmailChallengeClient(http, Options.Create(Config())).RedeemAsync(new(Mail, Challenge, code)));
        }

        [TestMethod]
        [DataRow("non200")]
        [DataRow("duplicate")]
        [DataRow("wrong-scheme")]
        [DataRow("missing")]
        [DataRow("oversize")]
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
                else if (variant == "oversize")
                    response.Headers.TryAddWithoutValidation("Authorization", "Bearer " + new string('a',8193));
                return Task.FromResult(response);
            });
            using HttpClient http = new(handler);
            IdentityService service = new(http, Options.Create(Config()), NullLogger<IdentityService>.Instance);
            AccessTokenResponse result = await new VerifiedEmailChallengeClient(http, Options.Create(Config())).RedeemAsync(new(Mail, Challenge, "00010203"));
            Assert.IsNull(result.Token);
        }

        [TestMethod]
        [DataRow(HttpStatusCode.BadRequest, "invalid_grant", HttpStatusCode.Unauthorized)]
        [DataRow(HttpStatusCode.Unauthorized, null, HttpStatusCode.Unauthorized)]
        [DataRow(HttpStatusCode.BadRequest, "registration_required", HttpStatusCode.BadRequest)]
        [DataRow(HttpStatusCode.ServiceUnavailable, "invalid_grant", HttpStatusCode.ServiceUnavailable)]
        [DataRow(HttpStatusCode.ServiceUnavailable, "temporarily_unavailable", HttpStatusCode.ServiceUnavailable)]
        [DataRow(HttpStatusCode.BadRequest, "future_auth_error", HttpStatusCode.BadRequest)]
        [DataRow(HttpStatusCode.BadRequest, null, HttpStatusCode.BadRequest)]
        public async Task Exchange_normalizes_only_invalid_grant_rejections(HttpStatusCode status, string? error, HttpStatusCode expected)
        {
            using Handler handler = new(_ => Task.FromResult(new HttpResponseMessage(status)
            {
                Content = JsonContent.Create(new { error }),
            }));
            using HttpClient http = new(handler);
            IdentityService service = new(http, Options.Create(Config()), NullLogger<IdentityService>.Instance);
            AccessTokenResponse result = await service.RefreshAccessTokenAsync("assertion", default);
            Assert.AreEqual(expected, result.StatusCode);
            Assert.AreEqual(error, result.Error);
            Assert.IsNull(result.Token);
        }

        [TestMethod]
        [DataRow("invalid_subject_token", HttpStatusCode.Unauthorized)]
        [DataRow(null, HttpStatusCode.BadRequest)]
        [DataRow("future_reason", HttpStatusCode.BadRequest)]
        public async Task Rfc_subject_rejection_is_distinct_from_a_malformed_request(string? reason, HttpStatusCode expected)
        {
            using Handler handler = new(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(new TokenExchangeError { Error = "invalid_request", Reason = reason }),
            }));
            using HttpClient http = new(handler);
            IdentityService service = new(http, Options.Create(Config()), NullLogger<IdentityService>.Instance);
            var result = await service.RefreshAccessTokenAsync("assertion", default);
            Assert.AreEqual(expected, result.StatusCode);
            Assert.AreEqual("invalid_request", result.Error);
        }

        [TestMethod]
        [DataRow("{")]
        [DataRow("{\"error\":\"invalid_grant\",\"error\":\"invalid_grant\"}")]
        [DataRow("{\"error\":42}")]
        [DataRow("{\"error\":\"private detail with spaces\"}")]
        public async Task Malformed_error_payload_is_not_interpreted_as_an_invalid_session(string body)
        {
            using Handler handler = new(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            }));
            using HttpClient http = new(handler);
            IdentityService service = new(http, Options.Create(Config()), NullLogger<IdentityService>.Instance);
            AccessTokenResponse result = await service.RefreshAccessTokenAsync("assertion", default);
            Assert.AreEqual(HttpStatusCode.BadRequest, result.StatusCode);
            Assert.IsNull(result.Error);
        }

        [TestMethod]
        public async Task Email_redemption_and_non_email_login_use_generic_error()
        {
            using Handler handler = new(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = JsonContent.Create(new { error = "credential_rejected" }),
            }));
            using HttpClient http = new(handler);
            IdentityService service = new(http, Options.Create(Config()), NullLogger<IdentityService>.Instance);
            var email = await new VerifiedEmailChallengeClient(http, Options.Create(Config())).RedeemAsync(new(Mail, Challenge, "00010203"));
            var generic = await service.RequestIDTokenAsync("Other", "example", null, default);
            Assert.AreEqual("credential_rejected", email.Error);
            Assert.AreEqual("credential_rejected", generic.Error);
            Assert.AreEqual("credential_rejected", (await new VerifiedEmailChallengeClient(http, Options.Create(Config())).BeginAsync(Mail)).Error);
            Assert.IsNull(email.Token);
            Assert.IsNull(generic.Token);
        }

        // Deliberately has no length and stalls only after headers arrive.
        private sealed class SlowJson : HttpContent
        {
            public SlowJson() => Headers.ContentType = new MediaTypeHeaderValue("application/json");
            protected override bool TryComputeLength(out long length) { length = 0; return false; }
            protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
                => SerializeToStreamAsync(stream, context, CancellationToken.None);
            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                await stream.WriteAsync(Encoding.UTF8.GetBytes("{}"), cancellationToken);
            }
        }

        [TestMethod]
        [DataRow("exchange-success")]
        [DataRow("exchange-failure")]
        [DataRow("challenge")]
        [DataRow("redemption")]
        [DataRow("generic-login")]
        public async Task Headers_only_response_cannot_outlive_the_credential_request_deadline(string path)
        {
            HttpStatusCode status = path switch
            {
                "exchange-success" => HttpStatusCode.OK,
                "challenge" => HttpStatusCode.Accepted,
                _ => HttpStatusCode.BadRequest
            };
            using Handler handler = new(_ => Task.FromResult(new HttpResponseMessage(status) { Content = new SlowJson() }));
            using HttpClient http = new(handler) { Timeout = TimeSpan.FromMilliseconds(200) };
            var configured = Options.Create(Config());
            var service = new IdentityService(http, configured, NullLogger<IdentityService>.Instance);
            var email = new VerifiedEmailChallengeClient(http, configured);
            Task request = path switch
            {
                "exchange-success" or "exchange-failure" => service.RefreshAccessTokenAsync("assertion", default),
                "challenge" => email.BeginAsync(Mail),
                "redemption" => email.RedeemAsync(new(Mail, Challenge, "00010203")),
                _ => service.RequestIDTokenAsync("Other", "fixture", null, default),
            };
            await Assert.ThrowsAsync<OperationCanceledException>(() => request);
        }

        [TestMethod]
        public async Task Caller_cancellation_during_body_read_is_not_reclassified_as_authentication_failure()
        {
            using Handler handler = new(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new SlowJson() }));
            using HttpClient http = new(handler) { Timeout = TimeSpan.FromMinutes(5) };
            using CancellationTokenSource caller = new(TimeSpan.FromMilliseconds(100));
            var service = new IdentityService(http, Options.Create(Config()), NullLogger<IdentityService>.Instance);
            await Assert.ThrowsAsync<OperationCanceledException>(() => service.RefreshAccessTokenAsync("assertion", caller.Token));
            Assert.IsTrue(caller.IsCancellationRequested);
        }

        private sealed class StreamingJson(string body) : HttpContent
        {
            public StreamingJson(string body, string mediaType) : this(body) => Headers.ContentType = new MediaTypeHeaderValue(mediaType);
            protected override bool TryComputeLength(out long length) { length = 0; return false; }
            protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
                => SerializeToStreamAsync(stream, context, CancellationToken.None);
            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(body);
                for (int offset = 0; offset < bytes.Length; offset += 4096)
                    await stream.WriteAsync(bytes.AsMemory(offset, Math.Min(4096, bytes.Length - offset)), cancellationToken);
            }
        }

        [TestMethod]
        [DataRow("oversize")]
        [DataRow("oversize-stream")]
        [DataRow("duplicate")]
        [DataRow("mixed-case-duplicate")]
        [DataRow("wrong-type")]
        public async Task Token_exchange_success_requires_bounded_unambiguous_json(string variant)
        {
            string body = "{\"access_token\":\"synthetic\",\"issued_token_type\":\"" + TokenExchangeProtocol.AccessTokenType + "\",\"token_type\":\"Bearer\",\"expires_in\":600";
            body += variant switch
            {
                "oversize" or "oversize-stream" => ",\"extra\":\"" + new string('a', 256 * 1024) + "\"}",
                "duplicate" => ",\"access_token\":\"other\"}",
                "mixed-case-duplicate" => ",\"ACCESS_TOKEN\":\"other\"}",
                _ => "}",
            };
            using Handler handler = new(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = variant == "oversize-stream" ? new StreamingJson(body, "application/json")
                    : new StringContent(body, Encoding.UTF8, variant == "wrong-type" ? "text/plain" : "application/json"),
            }));
            using HttpClient http = new(handler);
            var service = new IdentityService(http, Options.Create(Config()), NullLogger<IdentityService>.Instance);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => service.RefreshAccessTokenAsync("assertion", default));
        }

        [TestMethod]
        public void Generic_error_is_the_only_public_model_property()
        {
            LoginResult result = new() { Error = "registration_required" };
            Assert.AreEqual("registration_required", result.Error);
            string json = System.Text.Json.JsonSerializer.Serialize(result);
            Assert.Contains("\"Error\":\"registration_required\"", json);
            Assert.IsFalse(json.Contains("OAuthError", StringComparison.Ordinal));
            Assert.IsNull(typeof(LoginResult).GetProperty("OAuthError"));
            Assert.IsNull(typeof(AccessTokenResponse).GetProperty("OAuthError"));
        }

        private sealed class OtherMethod(string assertion) : IIdentityChallengeClient<int, Guid, Guid>
        {
            public AuthenticationKind Kind => AuthenticationKind.Authenticator;
            public Task<Guid> BeginAsync(int subject, CancellationToken cancellationToken = default)
                => Task.FromResult(Challenge);
            public Task<AccessTokenResponse> RedeemAsync(Guid credential, CancellationToken cancellationToken = default)
                => Task.FromResult(new AccessTokenResponse { StatusCode = HttpStatusCode.OK, Token = assertion });
        }

        [TestMethod]
        public async Task Non_email_method_uses_same_verified_assertion_completion()
        {
            Guid user = Guid.NewGuid();
            string assertion = Token(user);
            string access = Token(user);
            IIdentityChallengeClient<int, Guid, Guid> method = new OtherMethod(assertion);
            Guid challenge = await method.BeginAsync(42);
            AccessTokenResponse acquired = await method.RedeemAsync(challenge);
            using Handler handler = new(request =>
            {
                Assert.AreEqual("/token", request.RequestUri!.AbsolutePath);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new TokenExchangeResponse
                    {
                        AccessToken = access, IssuedTokenType = TokenExchangeProtocol.AccessTokenType,
                        TokenType = "Bearer", ExpiresIn = 300,
                    }),
                });
            });
            using HttpClient http = new(handler);
            IOptions<IdentityServiceOptions> options = Options.Create(Config());
            IdentityService service = new(http, options, NullLogger<IdentityService>.Instance);
            BrowserCache storage = new();
            await using LocalAuthenticator authenticator = new(options, service, storage);
            LoginResult result = await authenticator.CompleteLoginAsync(acquired.Token!, false);
            Assert.IsTrue(result.IsSuccess);
            Assert.AreEqual(access, authenticator.AccessToken?.EncodedToken);
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public async Task A_late_renewal_cannot_restore_or_replace_a_superseded_session(bool replace, bool denied)
        {
            Guid user = Guid.NewGuid();
            Guid other = Guid.NewGuid();
            string replacement = Token(other);
            BrowserCache storage = new() { IDToken = Token(user) };
            TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using Handler handler = new(async request =>
            {
                bool renewing = started.TrySetResult();
                if (renewing)
                {
                    await release.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    if (denied)
                        return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                }
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new TokenExchangeResponse
                    {
                        AccessToken = renewing ? Token(user) : replacement, IssuedTokenType = TokenExchangeProtocol.AccessTokenType,
                        TokenType = "Bearer", ExpiresIn = 300
                    }),
                };
            });
            using HttpClient http = new(handler);
            var options = Options.Create(Config());
            IdentityService service = new(http, options, NullLogger<IdentityService>.Instance);
            await using LocalAuthenticator authenticator = new(options, service, storage);
            var status = authenticator.GetAuthenticateStatus();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (replace)
            {
                var login = await authenticator.CompleteLoginAsync(Token(other), remember: true);
                Assert.IsTrue(login.IsSuccess);
            }
            else
                await authenticator.LogoutAsync();
            release.SetResult();
            Assert.IsFalse(await status.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreEqual(replace, authenticator.IDToken != null);
            Assert.AreEqual(replace, storage.IDToken != null);
            Assert.IsTrue((replace ? replacement : null) == authenticator.AccessToken?.EncodedToken);
            Assert.IsTrue((replace ? replacement : null) == storage.AccessToken);
        }

        [TestMethod]
        public async Task Delayed_renewal_storage_cannot_mix_credentials_when_reopening_a_replacement()
        {
            string oldGrant = Token(Guid.NewGuid());
            string newGrant = Token(Guid.NewGuid());
            BrowserCache storage = new() { IDToken = oldGrant };
            int exchanges = 0;
            using Handler handler = new(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new TokenExchangeResponse
                {
                    AccessToken = ++exchanges == 1 ? oldGrant : newGrant,
                    IssuedTokenType = TokenExchangeProtocol.AccessTokenType,
                    TokenType = "Bearer", ExpiresIn = 300
                })
            }));
            using HttpClient http = new(handler);
            var options = Options.Create(Config());
            IdentityService service = new(http, options, NullLogger<IdentityService>.Instance);
            await using LocalAuthenticator authenticator = new(options, service, storage) { PauseOnRead = true };
            var status = authenticator.GetAuthenticateStatus();
            await authenticator.Paused.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var replacement = authenticator.CompleteLoginAsync(newGrant, remember: true);
            authenticator.Release.TrySetResult();
            Assert.IsFalse(await status.WaitAsync(TimeSpan.FromSeconds(5)));
            var login = await replacement.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue(login.IsSuccess);
            Assert.IsTrue(authenticator.AccessToken?.EncodedToken == newGrant);
            Assert.IsTrue(storage.IDToken == newGrant);
            await using LocalAuthenticator reopened = new(options, service, storage);
            Assert.IsTrue(await reopened.GetAuthenticateStatus());
            Assert.IsTrue(reopened.IDToken?.EncodedToken == newGrant);
            Assert.IsTrue(reopened.AccessToken?.EncodedToken == newGrant);
            Assert.AreEqual(2, exchanges);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Resource_reply_from_a_previous_account_cannot_change_the_replacement(bool denied)
        {
            string previous = Token(Guid.NewGuid());
            string next = Token(Guid.NewGuid());
            BrowserCache storage = new() { IDToken = previous, AccessToken = previous };
            TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using Handler handler = new(async request =>
            {
                if (request.RequestUri?.AbsolutePath == "/token")
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new TokenExchangeResponse
                        {
                            AccessToken = next, IssuedTokenType = TokenExchangeProtocol.AccessTokenType,
                            TokenType = "Bearer", ExpiresIn = 300
                        })
                    };

                started.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(5));
                if (denied)
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new StorageSignature
                    {
                        Signature = "prior", Control = new StorageControl(1, "Invoice"),
                        Expiry = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds()
                    }),
                };
            });
            using HttpClient http = new(handler);
            var options = Options.Create(Config());
            IdentityService service = new(http, options, NullLogger<IdentityService>.Instance);
            await using LocalAuthenticator authenticator = new(options, service, storage);
            var old = authenticator.RetrieveResourceTokenAsync(ResourceType.AzureStorageTable, "Invoice", "owner", null);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var login = await authenticator.CompleteLoginAsync(next, remember: true);
            Assert.IsTrue(login.IsSuccess);
            release.SetResult();
            await Assert.ThrowsAsync<Niobium.ApplicationException>(() => old);
            Assert.IsTrue(await authenticator.GetAuthenticateStatus());
            Assert.IsTrue(storage.IDToken == next && storage.AccessToken == next);
            Assert.AreEqual(0, storage.ResourceTokens.Count);
        }

        [TestMethod]
        public async Task Complete_login_reports_normalized_unauthorized_to_the_consumer()
        {
            using Handler handler = new(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(new TokenExchangeError { Error = "invalid_request", Reason = "invalid_subject_token" }),
            }));
            using HttpClient http = new(handler);
            IOptions<IdentityServiceOptions> options = Options.Create(Config());
            IdentityService service = new(http, options, NullLogger<IdentityService>.Instance);
            BrowserCache storage = new();
            await using LocalAuthenticator authenticator = new(options, service, storage);
            LoginResult failed = await authenticator.CompleteLoginAsync(Token(Guid.NewGuid()), false);
            Assert.IsFalse(failed.IsSuccess);
            Assert.AreEqual(HttpStatusCode.Unauthorized, failed.StatusCode);
            Assert.AreEqual("invalid_request", failed.Error);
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
                Assert.IsTrue(request.Headers.CacheControl?.NoStore == true);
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
            Assert.AreEqual("registration_required", refused.Error);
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

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Remember_choice_survives_automatic_renewal_and_resource_access(bool remember)
        {
            Guid user = Guid.NewGuid();
            string assertion = Token(user);
            string expired = Token(user, DateTime.UtcNow.AddMinutes(-10));
            string renewed = Token(user);
            int exchanges = 0, signatures = 0;
            using Handler handler = new(request =>
            {
                if (request.RequestUri?.AbsolutePath == "/token")
                {
                    exchanges++;
                    Assert.AreEqual(HttpMethod.Post, request.Method);
                    Assert.AreEqual(App.ToString("D"), request.Headers.GetValues("X-Registered-App").Single());
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new TokenExchangeResponse
                        {
                            AccessToken = exchanges == 1 ? expired : renewed,
                            IssuedTokenType = TokenExchangeProtocol.AccessTokenType, TokenType = "Bearer", ExpiresIn = 300,
                        }),
                    });
                }
                signatures++;
                Assert.AreEqual("/rsas", request.RequestUri?.AbsolutePath);
                Assert.AreEqual(renewed, request.Headers.Authorization?.Parameter);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new StorageSignature
                    {
                        Signature = "fixture", Control = new StorageControl(1, "Invoice"),
                        Expiry = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds(),
                    }),
                });
            });
            using HttpClient http = new(handler);
            IOptions<IdentityServiceOptions> options = Options.Create(Config());
            IdentityService service = new(http, options, NullLogger<IdentityService>.Instance);
            BrowserCache storage = new();
            await using (LocalAuthenticator authenticator = new(options, service, storage))
            {
                LoginResult result = await authenticator.CompleteLoginAsync(assertion, remember);
                Assert.IsTrue(result.IsSuccess);
                Assert.AreEqual(2, exchanges); // expired returned token forced automatic same-assertion renewal
                Assert.AreEqual(renewed, authenticator.AccessToken?.EncodedToken);
                Assert.AreEqual("fixture", await authenticator.RetrieveResourceTokenAsync(ResourceType.AzureStorageTable, "Invoice", "owner", null));
                Assert.AreEqual("fixture", await authenticator.RetrieveResourceTokenAsync(ResourceType.AzureStorageTable, "Invoice", "owner", null));
                Assert.AreEqual(1, signatures); // still cached in memory if Remember disabled
                Assert.AreEqual(remember ? assertion : null, storage.IDToken);
                Assert.AreEqual(remember ? renewed : null, storage.AccessToken);
                Assert.AreEqual(remember ? 1 : 0, storage.ResourceTokens.Count);
            }
            await using LocalAuthenticator reopened = new(options, service, storage);
            Assert.AreEqual(remember, await reopened.GetAuthenticateStatus());
            if (remember)
            {
                Assert.AreEqual(renewed, reopened.AccessToken?.EncodedToken);
                Assert.AreEqual("fixture", await reopened.RetrieveResourceTokenAsync(ResourceType.AzureStorageTable, "Invoice", "owner", null));
                Assert.AreEqual(1, signatures);
                Assert.AreEqual(2, exchanges); // cached remembered token restored, no unnecessary exchange
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Existing_basic_login_still_requests_identity_with_GET_then_renews_with_POST(bool renewalDenied)
        {
            Guid user = Guid.NewGuid();
            string assertion = Token(user);
            string expired = Token(user, DateTime.UtcNow.AddMinutes(-10));
            string renewed = Token(user);
            int loginCalls = 0, exchangeCalls = 0;
            using Handler handler = new(request =>
            {
                if (request.RequestUri?.AbsolutePath == "/auth")
                {
                    loginCalls++;
                    Assert.AreEqual(HttpMethod.Get, request.Method);
                    Assert.AreEqual("Basic", request.Headers.Authorization?.Scheme);
                    Assert.AreEqual($"{App:D}|person:PIN:example",
                        Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization!.Parameter!)));
                    HttpResponseMessage result = new(HttpStatusCode.OK);
                    result.Headers.TryAddWithoutValidation("Authorization", $"Bearer {assertion}");
                    return Task.FromResult(result);
                }

                exchangeCalls++;
                Assert.AreEqual(HttpMethod.Post, request.Method);
                Assert.AreEqual("/token", request.RequestUri?.AbsolutePath);
                if (exchangeCalls == 2 && renewalDenied)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new TokenExchangeError { Error = "invalid_grant" }) });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new TokenExchangeResponse
                    {
                        AccessToken = exchangeCalls == 1 ? expired : renewed,
                        IssuedTokenType = TokenExchangeProtocol.AccessTokenType, TokenType = "Bearer", ExpiresIn = 300,
                    }),
                });
            });
            using HttpClient http = new(handler);
            IOptions<IdentityServiceOptions> options = Options.Create(Config());
            IdentityService service = new(http, options, NullLogger<IdentityService>.Instance);
            BrowserCache storage = new();
            await using LocalAuthenticator authenticator = new(options, service, storage);
            LoginResult login = await authenticator.LoginAsync(AuthenticationScheme.BasicLoginScheme, $"{App:D}|person", "PIN:example", false);
            Assert.AreEqual(!renewalDenied, login.IsSuccess);
            Assert.AreEqual(1, loginCalls);
            Assert.AreEqual(2, exchangeCalls);
            Assert.AreEqual(renewalDenied ? null : assertion, authenticator.IDToken?.EncodedToken);
            Assert.AreEqual(renewalDenied ? null : renewed, authenticator.AccessToken?.EncodedToken);
            Assert.IsNull(storage.IDToken);
            Assert.IsNull(storage.AccessToken);
            Assert.AreEqual(0, storage.ResourceTokens.Count);
        }

        [TestMethod]
        public async Task Switching_legacy_login_to_nonremembered_clears_even_identical_saved_tokens()
        {
            string assertion = Token(Guid.NewGuid());
            string access = Token(Guid.NewGuid());
            BrowserCache storage = new() { IDToken = assertion, AccessToken = access };
            storage.ResourceTokens.Add("1:Invoice:owner:", new StorageSignature
            {
                Signature = "prior", Control = new StorageControl(1, "Invoice"), Expiry = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds(),
            });
            int calls = 0;
            using Handler handler = new(request =>
            {
                calls++;
                if (request.RequestUri?.AbsolutePath == "/auth")
                {
                    HttpResponseMessage response = new(HttpStatusCode.OK);
                    response.Headers.TryAddWithoutValidation("Authorization", $"Bearer {assertion}");
                    return Task.FromResult(response);
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new TokenExchangeResponse
                    {
                        AccessToken = access, IssuedTokenType = TokenExchangeProtocol.AccessTokenType,
                        TokenType = "Bearer", ExpiresIn = 300,
                    }),
                });
            });
            using HttpClient http = new(handler);
            IOptions<IdentityServiceOptions> options = Options.Create(Config());
            IdentityService service = new(http, options, NullLogger<IdentityService>.Instance);
            await using LocalAuthenticator authenticator = new(options, service, storage);
            Assert.IsTrue(await authenticator.GetAuthenticateStatus());
            Assert.AreEqual(0, calls);
            LoginResult result = await authenticator.LoginAsync(AuthenticationScheme.BasicLoginScheme, $"{App:D}|person", "PIN:example", false);
            Assert.IsTrue(result.IsSuccess);
            Assert.AreEqual(2, calls);
            Assert.AreEqual(assertion, authenticator.IDToken?.EncodedToken);
            Assert.AreEqual(access, authenticator.AccessToken?.EncodedToken);
            Assert.IsNull(storage.IDToken);
            Assert.IsNull(storage.AccessToken);
            Assert.AreEqual(0, storage.ResourceTokens.Count);
        }

        [TestMethod]
        public async Task Access_and_resource_tokens_left_by_old_nonremembered_session_are_not_restored()
        {
            BrowserCache storage = new() { AccessToken = Token(Guid.NewGuid()) };
            storage.ResourceTokens.Add("1:Invoice:owner:", new StorageSignature
            {
                Signature = "old-fixture", Control = new StorageControl(1, "Invoice"),
                Expiry = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds(),
            });
            using Handler handler = new(_ => throw new InvalidOperationException("An orphaned grant must not trigger a request."));
            using HttpClient http = new(handler);
            IOptions<IdentityServiceOptions> options = Options.Create(Config());
            IdentityService service = new(http, options, NullLogger<IdentityService>.Instance);
            await using LocalAuthenticator authenticator = new(options, service, storage);
            Assert.IsFalse(await authenticator.GetAuthenticateStatus());
            Assert.IsNull(authenticator.IDToken);
            Assert.IsNull(authenticator.AccessToken);
            Assert.IsNull(storage.AccessToken);
            Assert.AreEqual(0, storage.ResourceTokens.Count);
        }

        [TestMethod]
        public async Task Blazor_authentication_provider_and_event_handler_notify_the_same_client_instance()
        {
            ServiceCollection registrations = new();
            registrations.AddIdentityBlazor();
            BrowserAuthenticator authenticator = new();
            registrations.AddSingleton<IAuthenticator>(authenticator);
            using ServiceProvider services = registrations.BuildServiceProvider();

            AuthenticationStateProvider provider = services.GetRequiredService<AuthenticationStateProvider>();
            IDomainEventHandler<IAuthenticator> handler = services.GetServices<IDomainEventHandler<IAuthenticator>>().Single();
            Assert.AreSame<object>(provider, handler);
            Assert.AreSame(provider, services.GetRequiredService<AuthenticationStateProvider>());
            Assert.IsFalse((await provider.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated == true);

            Task<AuthenticationState>? update = null;
            provider.AuthenticationStateChanged += state => update = state;
            authenticator.SignedIn = true;
            await handler.HandleAsync(new AuthenticationUpdatedEvent { IsAuthenticated = true });
            Assert.IsNotNull(update);
            Assert.IsTrue((await update).User.Identity?.IsAuthenticated == true);
            Assert.AreEqual("synthetic", (await update).User.FindFirst(ClaimTypes.Sid)?.Value);

            update = null;
            authenticator.SignedIn = false;
            await handler.HandleAsync(new AuthenticationUpdatedEvent { IsAuthenticated = false });
            Assert.IsNotNull(update);
            Assert.IsFalse((await update).User.Identity?.IsAuthenticated == true);
        }

        private sealed class BrowserAuthenticator : IAuthenticator
        {
            public bool SignedIn { get; set; }
            public JsonWebToken? IDToken => null;
            public JsonWebToken? AccessToken => null;
            public Task<bool> GetAuthenticateStatus(CancellationToken cancellationToken = default) => Task.FromResult(SignedIn);
            public Task<IEnumerable<Claim>?> GetClaimsAsync(CancellationToken cancellationToken = default)
                => Task.FromResult<IEnumerable<Claim>?>(SignedIn ? [new Claim(ClaimTypes.Sid, "synthetic")] : null);
            public Task<LoginResult> LoginAsync(string scheme, string identity, string? credential, bool remember, CancellationToken cancellationToken = default)
                => throw new NotSupportedException();
            public Task LogoutAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<string> RetrieveResourceTokenAsync(ResourceType type, string resource, string? partition = null, string? id = null, CancellationToken cancellationToken = default)
                => throw new NotSupportedException();
        }

        private static string Token(Guid user, DateTime? expires = null) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "synthetic", Audience = App.ToString("D"),
            NotBefore = DateTime.UtcNow.AddMinutes(-30),
            IssuedAt = DateTime.UtcNow.AddMinutes(-30),
            Expires = expires ?? DateTime.UtcNow.AddMinutes(5),
            Claims = new Dictionary<string, object> { ["sub"] = user.ToString("D") },
            SigningCredentials = new(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(new string('s', 64))), SecurityAlgorithms.HmacSha256),
        });

        private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> callback) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => callback(request);
        }

        private sealed class BrowserCache
        {
            public string? IDToken { get; set; }
            public string? AccessToken { get; set; }
            public Dictionary<string, StorageSignature> ResourceTokens { get; set; } = [];
        }

        private sealed class LocalAuthenticator(IOptions<IdentityServiceOptions> options, IdentityService service, BrowserCache? cache = null)
            : DefaultAuthenticator(options, service, new Lazy<IEnumerable<IDomainEventHandler<IAuthenticator>>>(() => []))
        {
            private readonly BrowserCache storage = cache ?? new();
            public string? StoredIDToken => storage.IDToken;
            public string? StoredToken => storage.AccessToken;
            protected override Task<string?> GetSavedIDTokenAsync() => Task.FromResult(storage.IDToken);
            protected override Task SaveIDTokenAsync(string? token) { storage.IDToken = token; return Task.CompletedTask; }
            internal bool PauseOnRead { get; set; }
            internal TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            protected override async Task<string?> GetSavedAccessTokenAsync()
            {
                var value = storage.AccessToken;
                if (PauseOnRead && AccessToken != null)
                {
                    PauseOnRead = false;
                    Paused.TrySetResult();
                    await Release.Task.WaitAsync(TimeSpan.FromSeconds(5));
                }
                return value;
            }
            protected override Task SaveAccessTokenAsync(string? token) { storage.AccessToken = token; return Task.CompletedTask; }
            protected override Task<IDictionary<string, StorageSignature>> GetSavedResourceTokensAsync()
                => Task.FromResult<IDictionary<string, StorageSignature>>(new Dictionary<string, StorageSignature>(storage.ResourceTokens));
            protected override Task SaveResourceTokensAsync(IDictionary<string, StorageSignature> resourceTokens)
            {
                storage.ResourceTokens = new(resourceTokens);
                return Task.CompletedTask;
            }
        }
    }
}
