using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Niobium.Identity;
using Niobium.Platform.Identity;

namespace Niobium.Platform.Tests
{
    [TestClass]
    public sealed class ApplicationExchangeMiddlewareTests
    {
        private const string Issuer = "https://identity.example.invalid";
        private const string Resource = "https://service.example.invalid";
        private const string Header = "X-Test-Application";
        private const string Audience = "service-internal";

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Verified_app_roles_and_descriptor_grants_round_trip(bool multiple)
        {
            using Fixture fixture = new(multiple);
            Guid app = multiple ? fixture.AppB : fixture.AppA;
            DefaultHttpContext context = await fixture.Exchange(app, multiple ? app.ToString("D") : null);
            Assert.AreEqual(200, context.Response.StatusCode);
            Assert.AreEqual("no-store", context.Response.Headers.CacheControl.ToString());
            Assert.AreEqual("no-cache", context.Response.Headers.Pragma.ToString());
            TokenExchangeResponse response = (await Response<TokenExchangeResponse>(context))!;
            Assert.AreEqual(TokenExchangeProtocol.AccessTokenType, response.IssuedTokenType);
            Assert.AreEqual("Bearer", response.TokenType);
            Assert.IsTrue(response.ExpiresIn > 0);
            ClaimsPrincipal principal = await fixture.Parser.ParseAsync(response.AccessToken);
            Assert.AreEqual(fixture.User.ToKey(), principal.FindFirst(ClaimTypes.Sid)?.Value);
            Assert.AreEqual(app.ToString("D"), principal.FindFirst(ClaimTypes.GroupSid)?.Value);
            Assert.AreEqual(Resource, principal.FindFirst(Niobium.Identity.Constants.ApplicationExchangeResourceClaim)?.Value);
            Assert.AreEqual(multiple ? Audience : Resource, new JsonWebToken(response.AccessToken).Audiences.Single());
            CollectionAssert.AreEqual(new[] { "User", "BILLER" }, principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToArray());
            Assert.AreEqual("Query,Add", principal.FindFirst("NB-1://table")?.Value);
            Assert.AreEqual((app.ToString("D"), fixture.User.ToString("D")), fixture.Roles.Lookup);
            CollectionAssert.AreEqual(new[] { (app, fixture.User, "User"), (app, fixture.User, "BILLER") }, fixture.Descriptor.Calls.ToArray());
        }

        [TestMethod]
        public async Task No_grants_and_no_assigned_roles_are_not_an_issuance_veto()
        {
            using Fixture fixture = new(false);
            fixture.Roles.Assigned = null;
            fixture.Descriptor.Granted = false;
            DefaultHttpContext context = await fixture.Exchange(fixture.AppA);
            Assert.AreEqual(200, context.Response.StatusCode);
            TokenExchangeResponse response = (await Response<TokenExchangeResponse>(context))!;
            ClaimsPrincipal principal = await fixture.Parser.ParseAsync(response.AccessToken);
            Assert.IsTrue(principal.IsInRole("User"));
            Assert.IsNull(principal.FindFirst("NB-1://table"));
        }

        [TestMethod]
        [DataRow("absent-selector")]
        [DataRow("unknown-selector")]
        [DataRow("other-app")]
        [DataRow("wrong-signed-group")]
        [DataRow("duplicate-header")]
        [DataRow("empty-registry")]
        [DataRow("duplicate-registry")]
        [DataRow("empty-guid-registry")]
        [DataRow("oversized-assertion")]
        [DataRow("wrong-issuer")]
        public async Task Invalid_application_or_assertion_never_reaches_eligibility_roles_or_grants(string variant)
        {
            Check check = new(TokenExchangeEligibility.Eligible);
            using Fixture fixture = new(true, check);
            string? selector = fixture.AppA.ToString("D");
            string? assertion = null;
            var headers = Array.Empty<string>();
            switch (variant)
            {
                case "absent-selector": selector = null; break;
                case "unknown-selector": selector = Guid.NewGuid().ToString("D"); break;
                case "other-app": selector = fixture.AppB.ToString("D"); break;
                case "wrong-signed-group": assertion = fixture.AssertFor(fixture.AppA, fixture.AppB); break;
                case "duplicate-header": headers = [fixture.AppA.ToString("D"), fixture.AppA.ToString("D")]; break;
                case "empty-registry": fixture.Configured.TokenExchangeApplicationIds = []; break;
                case "duplicate-registry": fixture.Configured.TokenExchangeApplicationIds = [fixture.AppA, fixture.AppA]; break;
                case "empty-guid-registry": fixture.Configured.TokenExchangeApplicationIds = [Guid.Empty, fixture.AppA]; break;
                case "oversized-assertion": fixture.Configured.TokenExchangeSubjectTokenMaximumLength = 8192; assertion = new string('a', 8193); break;
                case "wrong-issuer": assertion = fixture.AssertFor(fixture.AppA, issuer: "https://other.example.invalid"); break;
            }
            DefaultHttpContext context = await fixture.Exchange(fixture.AppA, selector, assertion: assertion, mutate: ctx =>
            {
                if (headers.Length > 0)
                    ctx.Request.Headers[Header] = headers;
            });
            await Refused(context, 400, "invalid_grant");
            Assert.AreEqual(0, check.Calls.Count);
            fixture.AssertNoEntitlementWork();
        }

        [TestMethod]
        [DataRow(TokenExchangeEligibility.RegistrationRequired, 400, "registration_required")]
        [DataRow(TokenExchangeEligibility.Denied, 400, "invalid_grant")]
        [DataRow(TokenExchangeEligibility.Unavailable, 503, "temporarily_unavailable")]
        public async Task Existing_registration_fact_controls_issuance_not_descriptors(TokenExchangeEligibility state, int status, string error)
        {
            Check check = new(state);
            using Fixture fixture = new(true, check);
            DefaultHttpContext context = await fixture.Exchange(fixture.AppB, fixture.AppB.ToString("D"));
            await Refused(context, status, error);
            CollectionAssert.AreEqual(new[] { (fixture.AppB, fixture.User) }, check.Calls.ToArray());
            fixture.AssertNoEntitlementWork();
        }

        [TestMethod]
        public async Task Eligible_registration_continues_to_shared_role_evaluation()
        {
            Check check = new(TokenExchangeEligibility.Eligible);
            using Fixture fixture = new(true, check);
            DefaultHttpContext context = await fixture.Exchange(fixture.AppB, fixture.AppB.ToString("D"));
            Assert.AreEqual(200, context.Response.StatusCode);
            CollectionAssert.AreEqual(new[] { (fixture.AppB, fixture.User) }, check.Calls.ToArray());
            Assert.IsNotNull(fixture.Roles.Lookup);
        }

        [TestMethod]
        [DataRow("GET", 405, "invalid_request")]
        [DataRow("query", 400, "invalid_request")]
        [DataRow("authorization", 400, "invalid_client")]
        [DataRow("charset", 400, "invalid_request")]
        [DataRow("body-limit", 400, "invalid_request")]
        [DataRow("ownership", 400, "invalid_request")]
        [DataRow("duplicate-form", 400, "invalid_request")]
        [DataRow("wrong-resource", 400, "invalid_target")]
        [DataRow("empty-resource-config", 400, "invalid_target")]
        [DataRow("wrong-client", 400, "invalid_client")]
        [DataRow("scope", 400, "invalid_scope")]
        public async Task Malformed_or_untrusted_requests_are_rejected_without_falling_through(string variant, int status, string error)
        {
            using Fixture fixture = new(true);
            string suffix = variant switch
            {
                "ownership" => "&billerId=untrusted",
                "duplicate-form" => "&resource=https%3A%2F%2Fother.example.invalid",
                "scope" => "&scope=invoicing.mcp.issue",
                "body-limit" => "&ignored=" + new string('a', 65537),
                _ => String.Empty,
            };
            if (variant == "empty-resource-config")
                fixture.Configured.TokenExchangeResource = String.Empty;
            DefaultHttpContext context = await fixture.Exchange(fixture.AppA, fixture.AppA.ToString("D"),
                resource: variant == "wrong-resource" ? "https://other.example.invalid" : Resource,
                client: variant == "wrong-client" ? "wrong" : "public-client", suffix: suffix,
                mutate: ctx =>
                {
                    switch (variant)
                    {
                        case "GET": ctx.Request.Method = "GET"; break;
                        case "query": ctx.Request.QueryString = new QueryString("?a=b"); break;
                        case "authorization": ctx.Request.Headers.Authorization = "Bearer synthetic"; break;
                        case "charset": ctx.Request.ContentType = "application/x-www-form-urlencoded;charset=utf-16"; break;
                    }
                });
            await Refused(context, status, error);
            if (status == 405)
                Assert.AreEqual("POST", context.Response.Headers.Allow.ToString());
            fixture.AssertNoEntitlementWork();
        }

        [TestMethod]
        [DataRow(RepositoryFailureKind.AccessDenied)]
        [DataRow(RepositoryFailureKind.Unavailable)]
        [DataRow(RepositoryFailureKind.Cancelled)]
        public async Task Unavailable_role_or_entitlement_read_never_mints_a_partial_token(RepositoryFailureKind kind)
        {
            RepositoryFailureException failure = new(kind, RepositoryWriteOutcome.NotApplicable,
                new InvalidOperationException("synthetic restricted provider detail"));
            using (Fixture roleFixture = new(false))
            {
                roleFixture.Roles.Failure = failure;
                DefaultHttpContext context = await roleFixture.Exchange(roleFixture.AppA, handleRepositoryFailure: true);
                await AssertRepositoryUnavailable(context);
                Assert.AreEqual(0, roleFixture.TokenBuilder.Calls);
                Assert.IsNotNull(roleFixture.Roles.Lookup);
                Assert.AreEqual(0, roleFixture.Descriptor.Calls.Count);
            }

            FailingEntitlementRepository entitlementRepository = new(failure);
            using (Fixture entitlementFixture = new(false, additionalDescriptor: new DatabaseEntitlementStore(entitlementRepository)))
            {
                DefaultHttpContext context = await entitlementFixture.Exchange(entitlementFixture.AppA, handleRepositoryFailure: true);
                await AssertRepositoryUnavailable(context);
                Assert.AreEqual(1, entitlementRepository.Calls);
                Assert.AreEqual(0, entitlementFixture.TokenBuilder.Calls);
                Assert.IsNotNull(entitlementFixture.Roles.Lookup);
                // Other descriptors can have been evaluated, but no partial claims are issued.
                Assert.IsTrue(entitlementFixture.Descriptor.Calls.Count > 0);
            }
        }

        private static async Task AssertRepositoryUnavailable(DefaultHttpContext context)
        {
            Assert.AreEqual(503, context.Response.StatusCode);
            Assert.AreEqual("no-store", context.Response.Headers.CacheControl.ToString());
            Assert.IsFalse(context.Response.Headers.ContainsKey("WWW-Authenticate"));
            Assert.IsFalse(context.Response.Headers.ContainsKey("Retry-After"));
            JsonElement payload = await Response<JsonElement>(context);
            Assert.AreEqual(503, payload.GetProperty("code").GetInt32());
            Assert.IsFalse(payload.TryGetProperty("access_token", out _));
            Assert.IsFalse(payload.GetRawText().Contains("synthetic restricted provider detail", StringComparison.Ordinal));
        }

        [TestMethod]
        public async Task Non_exchange_request_reaches_next()
        {
            using Fixture fixture = new(false);
            bool next = false;
            DefaultHttpContext context = new();
            context.Request.Path = "/other";
            await fixture.Middleware.InvokeAsync(context, _ => { next = true; return Task.CompletedTask; });
            Assert.IsTrue(next);
            fixture.AssertNoEntitlementWork();
        }

        private static async Task Refused(DefaultHttpContext context, int status, string error)
        {
            Assert.AreEqual(status, context.Response.StatusCode);
            Assert.AreEqual("no-store", context.Response.Headers.CacheControl.ToString());
            Assert.AreEqual("no-cache", context.Response.Headers.Pragma.ToString());
            Assert.AreEqual(error, (await Response<TokenExchangeError>(context))?.Error);
        }

        private static Task<T?> Response<T>(DefaultHttpContext context)
        {
            context.Response.Body.Position = 0;
            return JsonSerializer.DeserializeAsync<T>(context.Response.Body,
                new JsonSerializerOptions(JsonSerializerDefaults.Web)).AsTask();
        }

        [TestMethod]
        public async Task Rfc_mode_rejects_subject_with_distinct_reason_but_not_malformed_application_selection()
        {
            using Fixture fixture = new(multiple: true);
            fixture.Configured.UseRfc8693SubjectTokenErrors = true;
            DefaultHttpContext invalid = await fixture.Exchange(fixture.AppA, fixture.AppA.ToString("D"),
                assertion: fixture.AssertFor(fixture.AppB));
            Assert.AreEqual(400, invalid.Response.StatusCode);
            invalid.Response.Body.Position = 0;
            var rejected = await System.Text.Json.JsonSerializer.DeserializeAsync<TokenExchangeError>(invalid.Response.Body);
            Assert.AreEqual("invalid_request", rejected?.Error);
            Assert.AreEqual("invalid_subject_token", rejected?.Reason);

            DefaultHttpContext malformed = await fixture.Exchange(fixture.AppA);
            Assert.AreEqual(400, malformed.Response.StatusCode);
            malformed.Response.Body.Position = 0;
            var bad = await System.Text.Json.JsonSerializer.DeserializeAsync<TokenExchangeError>(malformed.Response.Body);
            Assert.AreEqual("invalid_request", bad?.Error);
            Assert.IsNull(bad?.Reason);
            fixture.AssertNoEntitlementWork();
        }

        private sealed class Fixture : IDisposable
        {
            private readonly RSA rsa = RSA.Create(2048);
            public Guid AppA { get; } = Guid.NewGuid();
            public Guid AppB { get; } = Guid.NewGuid();
            public Guid User { get; } = Guid.NewGuid();
            public IdentityServiceOptions Configured { get; }
            public RecordingRoleRepository Roles { get; } = new();
            public RecordingDescriptor Descriptor { get; } = new();
            public PrincipalParser Parser { get; }
            public RecordingTokenBuilder TokenBuilder { get; }
            public AccessTokenMiddleware Middleware { get; }

            public Fixture(bool multiple, Check? check = null, IEntitlementDescriptor? additionalDescriptor = null)
            {
                Configured = new()
                {
                    IDTokenPublicKey = rsa.ExportSubjectPublicKeyInfoPem(), IDTokenIssuer = Issuer,
                    IDTokenAudience = AppA.ToString("D"), TokenExchangeClientIds = ["public-client"],
                    AccessTokenIssuer = "https://service.example.invalid", AccessTokenSecret = new string('s', 64),
                    AccessTokenAudience = multiple ? Audience : Resource,
                    TokenExchangeApplicationIds = multiple ? [AppA, AppB] : null,
                    TokenExchangeApplicationHeader = multiple ? Header : null,
                    TokenExchangeResource = multiple ? Resource : null,
                };
                IOptions<IdentityServiceOptions> options = Options.Create(Configured);
                Parser = new(options);
                TokenBuilder = new(new BearerTokenBuilder(options));
                Middleware = new(new Lazy<IRepository<Role>>(() => Roles), new Lazy<IEnumerable<IEntitlementDescriptor>>(() =>
                    additionalDescriptor == null ? [Descriptor] : [Descriptor, additionalDescriptor]),
                    TokenBuilder, Parser, options,
                    new Lazy<IEnumerable<ITokenExchangeEligibility>>(() => check == null ? [] : [check]));
            }

            public string AssertFor(Guid app, Guid? group = null, string issuer = Issuer) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = issuer, Audience = app.ToString("D"), Expires = DateTime.UtcNow.AddMinutes(20),
                Claims = new Dictionary<string, object> { [ClaimTypes.Sid] = User.ToString("D"), [ClaimTypes.GroupSid] = (group ?? app).ToString("D") },
                SigningCredentials = new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = "0" }, SecurityAlgorithms.RsaSha256),
            });

            public async Task<DefaultHttpContext> Exchange(Guid app, string? selector = null, string? assertion = null,
                string resource = Resource, string client = "public-client", string suffix = "", Action<DefaultHttpContext>? mutate = null,
                bool handleRepositoryFailure = false)
            {
                using FormUrlEncodedContent form = new(TokenExchangeProtocol.CreateParameters(client, assertion ?? AssertFor(app), resource));
                string payload = await form.ReadAsStringAsync() + suffix;
                DefaultHttpContext context = new();
                // WriteAsJsonAsync requires the standard options services in ASP.NET hosts.
                context.RequestServices = new Microsoft.Extensions.DependencyInjection.ServiceCollection().BuildServiceProvider();
                context.Request.Path = "/token";
                context.Request.Method = "POST";
                context.Request.ContentType = "application/x-www-form-urlencoded";
                context.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(payload));
                // Deliberately omit Content-Length, simulating a chunked/unknown-length request.
                if (selector != null)
                    context.Request.Headers[Header] = selector;
                context.Response.Body = new MemoryStream();
                mutate?.Invoke(context);
                RequestDelegate exchange = ctx => Middleware.InvokeAsync(ctx, _ => throw new InvalidOperationException("Exchange must not fall through."));
                if (handleRepositoryFailure)
                    await new ErrorHandlingMiddleware(NullLogger<ErrorHandlingMiddleware>.Instance).InvokeAsync(context, exchange);
                else
                    await exchange(context);
                return context;
            }

            public void AssertNoEntitlementWork()
            {
                Assert.IsNull(Roles.Lookup);
                Assert.AreEqual(0, Descriptor.Calls.Count);
            }

            public void Dispose() => rsa.Dispose();
        }

        private sealed class Check(TokenExchangeEligibility state) : ITokenExchangeEligibility
        {
            public List<(Guid, Guid)> Calls { get; } = [];
            public Task<TokenExchangeEligibility> CheckAsync(Guid tenant, Guid user, CancellationToken cancellationToken)
            {
                Calls.Add((tenant, user));
                return Task.FromResult(state);
            }
        }

        private sealed class RecordingDescriptor : IEntitlementDescriptor
        {
            public bool IsHighOverhead => false;
            public bool Granted { get; set; } = true;
            public List<(Guid, Guid, string)> Calls { get; } = [];
            public bool CanDescribe(Guid tenant, Guid user, string role) => true;
            public Task<IEnumerable<EntitlementDescription>> DescribeAsync(Guid tenant, Guid user, string role)
            {
                Calls.Add((tenant, user, role));
                return Task.FromResult<IEnumerable<EntitlementDescription>>(Granted ? [new()
                {
                    Type = ResourceType.AzureStorageTable, Resource = "table", Permission = role == "User" ? "Query" : "Add",
                }] : []);
            }
        }

        private sealed class RecordingTokenBuilder(ITokenBuilder inner) : ITokenBuilder
        {
            public int Calls { get; private set; }
            public Task<string> BuildAsync(Guid tenant, string mainIdentity, IEnumerable<KeyValuePair<string, string>>? claims = null,
                string? audience = null, IEnumerable<string>? roles = null)
            {
                Calls++;
                return inner.BuildAsync(tenant, mainIdentity, claims, audience, roles);
            }
        }

        private sealed class FailingEntitlementRepository(RepositoryFailureException failure) : IRepository<Entitlement>
        {
            public int Calls { get; private set; }
            public Task<Entitlement?> RetrieveAsync(string partitionKey, string rowKey, IList<string>? fields = null, CancellationToken cancellationToken = default)
            {
                Calls++;
                return Task.FromException<Entitlement?>(failure);
            }
            public Task<bool> ExistsAsync(string partitionKey, string rowKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<IEnumerable<Entitlement>> CreateAsync(IEnumerable<Entitlement> entities, bool replaceIfExist = false, DateTimeOffset? expiry = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<IEnumerable<Entitlement>> UpdateAsync(IEnumerable<Entitlement> entities, bool preconditionCheck = true, bool mergeIfExists = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task DeleteAsync(IEnumerable<Entitlement> entities, bool preconditionCheck = true, bool successIfNotExist = true, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<EntityBag<Entitlement>> GetAsync(int limit, string? continuationToken = null, IList<string>? fields = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<EntityBag<Entitlement>> GetAsync(string partitionKey, int limit, string? continuationToken = null, IList<string>? fields = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public IAsyncEnumerable<Entitlement> GetAsync(IList<string>? fields = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public IAsyncEnumerable<Entitlement> GetAsync(string partitionKey, IList<string>? fields = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        }

        private sealed class RecordingRoleRepository : IRepository<Role>
        {
            public (string, string)? Lookup { get; private set; }
            public string? Assigned { get; set; } = "BILLER";
            public RepositoryFailureException? Failure { get; set; }
            public Task<Role?> RetrieveAsync(string partitionKey, string rowKey, IList<string>? fields = null, CancellationToken cancellationToken = default)
            {
                Lookup = (partitionKey, rowKey);
                if (Failure is { } failure)
                    return Task.FromException<Role?>(failure);
                return Task.FromResult<Role?>(Assigned == null ? null : new() { Tenant = Guid.Parse(partitionKey), User = Guid.Parse(rowKey), Roles = Assigned });
            }
            public Task<bool> ExistsAsync(string partitionKey, string rowKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<IEnumerable<Role>> CreateAsync(IEnumerable<Role> entities, bool replaceIfExist = false, DateTimeOffset? expiry = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<IEnumerable<Role>> UpdateAsync(IEnumerable<Role> entities, bool preconditionCheck = true, bool mergeIfExists = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task DeleteAsync(IEnumerable<Role> entities, bool preconditionCheck = true, bool successIfNotExist = true, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<EntityBag<Role>> GetAsync(int limit, string? continuationToken = null, IList<string>? fields = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<EntityBag<Role>> GetAsync(string partitionKey, int limit, string? continuationToken = null, IList<string>? fields = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public IAsyncEnumerable<Role> GetAsync(IList<string>? fields = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public IAsyncEnumerable<Role> GetAsync(string partitionKey, IList<string>? fields = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        }
    }
}
