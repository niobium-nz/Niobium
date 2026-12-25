using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.WebUtilities;
using System.Text;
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
        IOptions<IdentityServiceOptions> options,
        Lazy<IEnumerable<ITokenExchangeEligibility>> eligibility) : IMiddleware
    {
        private const int MaximumBodyBytes = 65536;

        private static readonly HashSet<string> OwnershipFields = new(StringComparer.OrdinalIgnoreCase)
        {
            "biller", "billerId", "tenant", "tenantId", "managementGroup", "managementGroupId",
            "subject", "userId", "appId", "application", "applicationId",
        };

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
                await ErrorAsync(context, TokenExchangeErrorCodes.InvalidRequest, StatusCodes.Status405MethodNotAllowed);
                return;
            }
            if (req.Query.Count != 0 || req.ContentLength is > MaximumBodyBytes
                || !MediaTypeHeaderValue.TryParse(req.ContentType, out MediaTypeHeaderValue? mediaType)
                || !String.Equals(mediaType.MediaType, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase)
                || (!String.IsNullOrEmpty(mediaType.CharSet) && !String.Equals(mediaType.CharSet.Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase)))
            {
                await ErrorAsync(context, TokenExchangeErrorCodes.InvalidRequest);
                return;
            }
            // This generic endpoint accepts public integrations only. A client ID is not a secret.
            if (req.Headers.ContainsKey("Authorization"))
            {
                await ErrorAsync(context, TokenExchangeErrorCodes.InvalidClient);
                return;
            }

            IFormCollection form;
            try
            {
                form = await ReadBoundedFormAsync(req, context.RequestAborted);
            }
            catch (Exception exception) when (exception is InvalidDataException or BadHttpRequestException or IOException or DecoderFallbackException)
            {
                await ErrorAsync(context, TokenExchangeErrorCodes.InvalidRequest);
                return;
            }

            if (form.Keys.Any(OwnershipFields.Contains))
            {
                await ErrorAsync(context, TokenExchangeErrorCodes.InvalidRequest);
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
                await ErrorAsync(context, TokenExchangeErrorCodes.InvalidClient);
                return;
            }
            string resource = configured.TokenExchangeResource ?? configured.AccessTokenAudience;
            if (!TokenExchangeProtocol.IsResourceIdentifier(resource) || String.IsNullOrWhiteSpace(configured.AccessTokenAudience)
                || !String.Equals(request.Resource, resource, StringComparison.Ordinal))
            {
                await ErrorAsync(context, TokenExchangeErrorCodes.InvalidTarget);
                return;
            }
            // Existing application roles and resource entitlements are not OAuth scopes.
            // A service-specific authorization server must own its scope-aware issuance.
            if (request.Scope != null)
            {
                await ErrorAsync(context, TokenExchangeErrorCodes.InvalidScope);
                return;
            }

            string? applicationAudience = ResolveApplication(configured, req);
            if (applicationAudience == null || configured.TokenExchangeSubjectTokenMaximumLength <= 0
                || request.SubjectToken.Length > configured.TokenExchangeSubjectTokenMaximumLength)
            {
                // An unknown selector/oversized assertion is a request error. It is
                // not proof that a previously established client session is invalid.
                await ErrorAsync(context, configured.UseRfc8693SubjectTokenErrors
                    ? TokenExchangeErrorCodes.InvalidRequest : TokenExchangeErrorCodes.InvalidGrant);
                return;
            }

            ClaimsPrincipal principal;
            try
            {
                principal = await principalParser.ParseIdentityAssertionAsync(request.SubjectToken, applicationAudience, context.RequestAborted);
            }
            catch (Niobium.ApplicationException)
            {
                await SubjectRejectedAsync(context, configured);
                return;
            }
            if (!principal.TryGetClaim(ClaimTypes.Sid, out Guid user)
                || !principal.TryGetClaim(ClaimTypes.GroupSid, out Guid tenant))
            {
                await SubjectRejectedAsync(context, configured);
                return;
            }

            // Eligibility is an existing host business fact, not a new source of claims.
            // Zero registrations preserve generic issuance; multiple registrations fail closed.
            ITokenExchangeEligibility? check = eligibility.Value.SingleOrDefault();
            if (check != null)
            {
                TokenExchangeEligibility result = await check.CheckAsync(tenant, user, context.RequestAborted);
                if (result != TokenExchangeEligibility.Eligible)
                {
                    if (result == TokenExchangeEligibility.Unavailable)
                        await ErrorAsync(context, TokenExchangeErrorCodes.TemporarilyUnavailable, StatusCodes.Status503ServiceUnavailable);
                    else
                        await ErrorAsync(context, result == TokenExchangeEligibility.RegistrationRequired ? TokenExchangeErrorCodes.RegistrationRequired : TokenExchangeErrorCodes.InvalidGrant);
                    return;
                }
            }

            List<string> roles = [configured.DefaultRole];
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

            claims.Add(new(Niobium.Identity.Constants.ApplicationExchangeResourceClaim, resource));
            string sid = user.ToKey();
            string token = await tokenBuilder.BuildAsync(tenant, sid, claims, audience: configured.AccessTokenAudience, roles: roles);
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

        private static string? ResolveApplication(IdentityServiceOptions configured, HttpRequest request)
        {
            Guid[] applications;
            if (configured.TokenExchangeApplicationIds == null)
            {
                if (!Guid.TryParseExact(configured.IDTokenAudience, "D", out Guid app)
                    || app == Guid.Empty || configured.IDTokenAudience != app.ToString("D"))
                    return null;
                applications = [app];
            }
            else
            {
                applications = configured.TokenExchangeApplicationIds;
                if (applications.Length == 0 || applications.Any(id => id == Guid.Empty)
                    || applications.Distinct().Count() != applications.Length)
                    return null;
            }

            string? header = configured.TokenExchangeApplicationHeader;
            if (header != null)
            {
                // A designated selector is only a routing hint. The strict assertion parser
                // independently verifies both the selected audience and the signed GroupSid.
                if (String.IsNullOrWhiteSpace(header))
                    return null;
                if (request.Headers.TryGetValue(header, out var values))
                {
                    if (values.Count != 1 || !Guid.TryParseExact(values[0], "D", out Guid selected)
                        || !applications.Contains(selected))
                        return null;
                    return selected.ToString("D");
                }
            }
            return applications.Length == 1 ? applications[0].ToString("D") : null;
        }

        // Bound the actual transmitted bytes, not just Content-Length (which may be absent),
        // before parsing. This endpoint consumes the request; no downstream body replay is needed.
        private static async Task<IFormCollection> ReadBoundedFormAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[MaximumBodyBytes + 1];
            int length = 0;
            while (length < buffer.Length)
            {
                int count = await request.Body.ReadAsync(buffer.AsMemory(length), cancellationToken);
                if (count == 0)
                    break;
                length += count;
            }
            if (length > MaximumBodyBytes)
                throw new InvalidDataException("The token exchange body exceeds the limit.");

            using MemoryStream body = new(buffer, 0, length, writable: false);
            FormReader reader = new(body, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true))
            {
                ValueCountLimit = 16,
                KeyLengthLimit = 128,
                ValueLengthLimit = MaximumBodyBytes,
            };
            return new FormCollection(await reader.ReadFormAsync(cancellationToken));
        }

        private static Task SubjectRejectedAsync(HttpContext context, IdentityServiceOptions configured)
            => configured.UseRfc8693SubjectTokenErrors
                ? ErrorAsync(context, TokenExchangeErrorCodes.InvalidRequest, reason: TokenExchangeErrorReasons.InvalidSubjectToken)
                : ErrorAsync(context, TokenExchangeErrorCodes.InvalidGrant);

        private static Task ErrorAsync(HttpContext context, string error, int status = StatusCodes.Status400BadRequest,
            string? reason = null)
        {
            context.Response.StatusCode = status;
            return context.Response.WriteAsJsonAsync(new TokenExchangeError { Error = error, Reason = reason }, context.RequestAborted);
        }
    }
}
