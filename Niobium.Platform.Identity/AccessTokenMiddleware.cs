using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.IdentityModel.JsonWebTokens;
using System.Net.Http.Headers;
using Niobium.Identity;
using System.Security.Claims;

namespace Niobium.Platform.Identity
{
    internal sealed class AccessTokenMiddleware(
        Lazy<IRepository<Role>> repository,
        Lazy<IEnumerable<IEntitlementDescriptor>> descriptors,
        ITokenBuilder tokenBuilder,
        PrincipalParser principalParser,
        IOptions<IdentityServiceOptions> options) : IMiddleware
    {
        public async Task InvokeAsync(HttpContext context, RequestDelegate next)
        {
            HttpRequest req = context.Request;
            if (!req.Path.HasValue || !req.Path.Value.Equals($"/{options.Value.AccessTokenEndpoint.TrimStart('/')}", StringComparison.OrdinalIgnoreCase))
            {
                await next(context);
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.Pragma = "no-cache";

            if (!HttpMethods.IsPost(req.Method))
            {
                context.Response.Headers.Allow = HttpMethods.Post;
                await ErrorAsync(context, "invalid_request", StatusCodes.Status405MethodNotAllowed);
                return;
            }
            if (req.Query.Count != 0 || req.ContentLength is > 65536
                || !MediaTypeHeaderValue.TryParse(req.ContentType, out MediaTypeHeaderValue? mediaType)
                || !String.Equals(mediaType.MediaType, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
            {
                await ErrorAsync(context, "invalid_request");
                return;
            }
            // This generic endpoint accepts public integrations only. A client ID is not a secret.
            if (req.Headers.ContainsKey("Authorization"))
            {
                await ErrorAsync(context, "invalid_client");
                return;
            }

            IFormCollection form;
            try
            {
                form = await req.ReadFormAsync(new FormOptions { ValueCountLimit = 16, KeyLengthLimit = 128, ValueLengthLimit = 65536 }, context.RequestAborted);
            }
            catch (InvalidDataException)
            {
                await ErrorAsync(context, "invalid_request");
                return;
            }
            catch (BadHttpRequestException)
            {
                await ErrorAsync(context, "invalid_request");
                return;
            }

            if (!TokenExchangeRequest.TryParse(form, out TokenExchangeRequest? request, out string error))
            {
                await ErrorAsync(context, error);
                return;
            }

            IdentityServiceOptions configured = options.Value;
            if (configured.TokenExchangeClientIds == null
                || !configured.TokenExchangeClientIds.Contains(request.ClientId, StringComparer.Ordinal))
            {
                await ErrorAsync(context, "invalid_client");
                return;
            }
            if (!TokenExchangeProtocol.IsResourceIdentifier(configured.AccessTokenAudience)
                || !String.Equals(request.Resource, configured.AccessTokenAudience, StringComparison.Ordinal))
            {
                await ErrorAsync(context, "invalid_target");
                return;
            }
            // Existing application roles and resource entitlements are not OAuth scopes.
            // A service-specific authorization server must own its scope-aware issuance.
            if (request.Scope != null)
            {
                await ErrorAsync(context, "invalid_scope");
                return;
            }

            ClaimsPrincipal principal;
            try
            {
                principal = await principalParser.ParseIdentityAssertionAsync(request.SubjectToken, configured.IDTokenAudience, context.RequestAborted);
            }
            catch (Niobium.ApplicationException)
            {
                await ErrorAsync(context, "invalid_grant");
                return;
            }
            if (!principal.TryGetClaim(ClaimTypes.Sid, out Guid user)
                || !principal.TryGetClaim(ClaimTypes.GroupSid, out Guid tenant))
            {
                await ErrorAsync(context, "invalid_grant");
                return;
            }

            List<string> roles = [options.Value.DefaultRole];
            Role? entity = await repository.Value.RetrieveAsync(Role.BuildPartitionKey(tenant), Role.BuildRowKey(user), cancellationToken: context.RequestAborted);
            if (entity != null)
            {
                roles.AddRange(entity.GetRoles());
            }

            List<EntitlementDescription> entitlements = [];
            IOrderedEnumerable<IEntitlementDescriptor> orderedDescriptors = descriptors.Value.OrderBy(d => d.IsHighOverhead);

            foreach (IEntitlementDescriptor? descriptor in orderedDescriptors)
            {
                foreach (string role in roles)
                {
                    if (descriptor.CanDescribe(tenant, user, role))
                    {
                        IEnumerable<EntitlementDescription> es = await descriptor.DescribeAsync(tenant, user, role);
                        entitlements.AddRange(es);
                    }
                }
            }

            List<KeyValuePair<string, string>> claims = [.. entitlements.Select(e =>
                new
                {
                    Resource = $"{Constants.CustomClaimPrefix}{(int)e.Type}://{e.Resource}",
                    e.Permission
                })
                .GroupBy(e => e.Resource)
                .Select(e => new KeyValuePair<string, string>(e.Key, string.Join(Entitlements.ValueSplitor[0], e.Select(x => x.Permission))))];

            string sid = user.ToKey();
            string token = await tokenBuilder.BuildAsync(tenant, sid, claims, audience: request.Resource, roles: roles);
            long expiresIn = (long)Math.Floor((new JsonWebToken(token).ValidTo - DateTime.UtcNow).TotalSeconds);
            if (expiresIn <= 0)
                throw new InvalidOperationException("The issued access token is already expired.");

            await context.Response.WriteAsJsonAsync(new TokenExchangeResponse
            {
                AccessToken = token,
                IssuedTokenType = TokenExchangeProtocol.AccessTokenType,
                TokenType = "Bearer",
                ExpiresIn = expiresIn,
            }, context.RequestAborted);
        }

        private static Task ErrorAsync(HttpContext context, string error, int status = StatusCodes.Status400BadRequest)
        {
            context.Response.StatusCode = status;
            return context.Response.WriteAsJsonAsync(new TokenExchangeError { Error = error }, context.RequestAborted);
        }
    }
}
