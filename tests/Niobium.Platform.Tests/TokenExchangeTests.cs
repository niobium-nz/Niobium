using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Niobium.Identity;
using Niobium.Platform.Identity;

namespace Niobium.Platform.Tests
{
    [TestClass]
    public sealed class TokenExchangeTests
    {
        private const string Resource = "https://service.example.invalid/api";
        private const string Issuer = "https://identity.example.invalid";

        private static Dictionary<string, StringValues> Form()
            => TokenExchangeProtocol.CreateParameters("public-client", "synthetic-assertion", Resource)
                .ToDictionary(p => p.Key, p => new StringValues(p.Value), StringComparer.Ordinal);

        [TestMethod]
        public void Form_contains_RFC8693_parameters()
        {
            Assert.IsTrue(TokenExchangeRequest.TryParse(new FormCollection(Form()), out TokenExchangeRequest? request, out string error));
            Assert.AreEqual(String.Empty, error);
            Assert.IsNotNull(request);
            Assert.AreEqual(Resource, request.Resource);
            Assert.AreEqual("public-client", request.ClientId);
        }

        [TestMethod]
        [DataRow("grant_type", "password", "unsupported_grant_type")]
        [DataRow("subject_token_type", "urn:ietf:params:oauth:token-type:id_token", "invalid_request")]
        [DataRow("requested_token_type", "urn:ietf:params:oauth:token-type:refresh_token", "invalid_request")]
        [DataRow("subject_token", "", "invalid_request")]
        [DataRow("client_id", "", "invalid_request")]
        [DataRow("resource", "niobium.client", "invalid_target")]
        [DataRow("resource", "https://service.example.invalid/api#fragment", "invalid_target")]
        [DataRow("audience", "another-service", "invalid_target")]
        [DataRow("actor_token", "synthetic", "invalid_request")]
        [DataRow("client_secret", "synthetic", "invalid_client")]
        public void Unsupported_or_malformed_forms_are_rejected(string key, string value, string expected)
        {
            Dictionary<string, StringValues> fields = Form();
            fields[key] = value;
            Assert.IsFalse(TokenExchangeRequest.TryParse(new FormCollection(fields), out _, out string error));
            Assert.AreEqual(expected, error);
        }

        [TestMethod]
        public void Duplicate_resource_is_rejected()
        {
            Dictionary<string, StringValues> fields = Form();
            fields["resource"] = new StringValues([Resource, "https://other.example.invalid/api"]);
            Assert.IsFalse(TokenExchangeRequest.TryParse(new FormCollection(fields), out _, out string error));
            Assert.AreEqual("invalid_request", error);
        }

        [TestMethod]
        [DataRow("valid")]
        [DataRow("issuer")]
        [DataRow("audience")]
        [DataRow("multiple-audiences")]
        [DataRow("app")]
        [DataRow("expired")]
        [DataRow("future")]
        [DataRow("key")]
        [DataRow("algorithm")]
        [DataRow("missing-subject")]
        [DataRow("empty-audience")]
        public async Task Identity_assertion_is_bound_to_one_application(string variant)
        {
            using RSA trusted = RSA.Create(2048);
            using RSA other = RSA.Create(2048);
            Guid app = Guid.NewGuid();
            Guid user = Guid.NewGuid();
            string audience = app.ToString("D");
            DateTime now = DateTime.UtcNow;
            Dictionary<string, object> claims = new()
            {
                [ClaimTypes.GroupSid] = variant == "app" ? Guid.NewGuid().ToString() : audience,
            };
            if (variant != "missing-subject")
                claims.Add(ClaimTypes.Sid, user.ToString());
            if (variant == "multiple-audiences")
                claims.Add("aud", new[] { audience, Guid.NewGuid().ToString() });

            SecurityTokenDescriptor descriptor = new()
            {
                Issuer = variant == "issuer" ? "https://other.example.invalid" : Issuer,
                Audience = variant == "multiple-audiences" ? null : variant == "audience" ? Guid.NewGuid().ToString() : audience,
                Claims = claims,
                IssuedAt = variant == "expired" ? now.AddHours(-1) : now,
                NotBefore = variant == "future" ? now.AddMinutes(10) : now.AddHours(-1),
                Expires = variant == "expired" ? now.AddMinutes(-10) : now.AddHours(1),
                SigningCredentials = new SigningCredentials(new RsaSecurityKey(variant == "key" ? other : trusted) { KeyId = "0" },
                    variant == "algorithm" ? SecurityAlgorithms.RsaSha384 : SecurityAlgorithms.RsaSha256),
            };
            string token = new JsonWebTokenHandler().CreateToken(descriptor);
            PrincipalParser parser = new(Options.Create(new IdentityServiceOptions
            {
                IDTokenPublicKey = trusted.ExportSubjectPublicKeyInfoPem(),
                IDTokenIssuer = Issuer,
            }));
            if (variant == "valid")
            {
                ClaimsPrincipal principal = await parser.ParseIdentityAssertionAsync(token, audience);
                Assert.AreEqual(user.ToString(), principal.FindFirst(ClaimTypes.Sid)!.Value);

                ClaimsPrincipal repeated = await parser.ParseIdentityAssertionAsync(token, audience);
                Assert.AreEqual(user.ToString(), repeated.FindFirst(ClaimTypes.Sid)!.Value);
            }
            else
            {
                _ = await Assert.ThrowsExactlyAsync<Niobium.ApplicationException>(async () =>
                    await parser.ParseIdentityAssertionAsync(token, variant == "empty-audience" ? String.Empty : audience));
            }
        }

        [TestMethod]
        public async Task Channel_uses_form_POST_and_JSON_response_not_Authorization_header()
        {
            using CaptureHandler handler = new();
            using HttpClient http = new(handler);
            Niobium.Channel.Identity.IdentityService service = new(http, Options.Create(new Niobium.Channel.Identity.IdentityServiceOptions
            {
                App = Guid.NewGuid(),
                IDTokenHost = "https://identity.example.invalid",
                IDTokenEndpoint = "/auth",
                AccessTokenHost = "https://service.example.invalid",
                AccessTokenEndpoint = "/token",
                AccessTokenAudience = Resource,
                ResourceTokenHost = "https://service.example.invalid",
                ResourceTokenEndpoint = "/rsas",
                TokenExchangeClientId = "public-client",
            }), NullLogger<Niobium.Channel.Identity.IdentityService>.Instance);

            Niobium.Channel.Identity.AccessTokenResponse result = await service.RefreshAccessTokenAsync("synthetic+assertion&value", CancellationToken.None);
            Assert.AreEqual("synthetic-service-token", result.Token);
            Assert.AreEqual(HttpMethod.Post, handler.Method);
            Assert.AreEqual("application/x-www-form-urlencoded", handler.ContentType);
            Assert.IsFalse(handler.HasAuthorization);
            Assert.IsNotNull(handler.Body);
            Assert.Contains("subject_token=synthetic%2Bassertion%26value", handler.Body);
            Assert.Contains("client_id=public-client", handler.Body);
        }

        private sealed class CaptureHandler : HttpMessageHandler
        {
            public HttpMethod? Method { get; private set; }
            public string? ContentType { get; private set; }
            public string? Body { get; private set; }
            public bool HasAuthorization { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Method = request.Method;
                ContentType = request.Content?.Headers.ContentType?.MediaType;
                HasAuthorization = request.Headers.Authorization != null;
                Body = await request.Content!.ReadAsStringAsync(cancellationToken);
                HttpResponseMessage response = new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new TokenExchangeResponse
                    {
                        AccessToken = "synthetic-service-token",
                        IssuedTokenType = TokenExchangeProtocol.AccessTokenType,
                        TokenType = "Bearer",
                        ExpiresIn = 300,
                    }),
                };
                response.Headers.TryAddWithoutValidation("Authorization", "Bearer ignored-header-token");
                return response;
            }
        }
    }
}
