using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Niobium.Identity;
using System.Collections.Frozen;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace Niobium.Platform.Identity;

public static class EntitlementProvisioningRegistration
{
    private sealed class Registration { }

    /// <summary>
    /// Explicit opt-in only. The host must supply its current-authority business policy,
    /// private Role and RoleProvisioningOperation repositories and a protected server surface.
    /// No API routes, privileges or automatic grants are installed.
    /// </summary>
    public static IServiceCollection AddEntitlementProvisioning(this IServiceCollection services, IEnumerable<string> managedRoles,
        IEnumerable<string>? actorAuthorityRoles = null)
    {
        ArgumentNullException.ThrowIfNull(managedRoles);
        string[] roles = [.. managedRoles];
        string[] authorityRoles = [.. actorAuthorityRoles ?? []];
        if (roles.Length == 0 || roles.Any(role => !EntitlementProvisioningRoleSet.IsCanonical(role))
            || roles.Distinct(StringComparer.Ordinal).Count() != roles.Length)
            throw new ArgumentException("An explicit, unique, canonical managed role allowlist is required.", nameof(managedRoles));
        if (authorityRoles.Any(role => !EntitlementProvisioningRoleSet.IsCanonical(role))
            || authorityRoles.Distinct(StringComparer.Ordinal).Count() != authorityRoles.Length
            || authorityRoles.Intersect(roles, StringComparer.Ordinal).Any())
            throw new ArgumentException("Actor authority roles must be canonical and disjoint from managed target roles.", nameof(actorAuthorityRoles));
        if (!services.TryBeginModuleRegistration<Registration>())
            throw new InvalidOperationException("The entitlement provisioning authority is already configured.");
        services.AddSingleton(sp => new EntitlementProvisioningRoleSet(roles, sp.GetRequiredService<IOptions<IdentityServiceOptions>>(), authorityRoles));
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpContextAccessor();
        services.AddDomain<RoleMembershipDomain, Role>();
        services.AddDomain<RoleProvisioningIntentDomain, RoleProvisioningOperation>();
        services.AddTransient<IEntitlementProvisioningActorSource, HttpEntitlementProvisioningActorSource>();
        services.AddTransient<ICurrentActorStoredRoleMembership, CurrentActorStoredRoleMembership>();
        services.AddTransient<IEntitlementProvisioningService, EntitlementProvisioningService>();
        return services;
    }
}

internal sealed class EntitlementProvisioningRoleSet
{
    private readonly FrozenSet<string> allowed;
    private readonly FrozenSet<string> authorityRoles;
    private readonly IOptions<IdentityServiceOptions> identity;

    internal EntitlementProvisioningRoleSet(IEnumerable<string> roles, IOptions<IdentityServiceOptions> identity,
        IEnumerable<string>? actorAuthorityRoles = null)
    {
        allowed = roles.ToFrozenSet(StringComparer.Ordinal);
        authorityRoles = (actorAuthorityRoles ?? []).ToFrozenSet(StringComparer.Ordinal);
        this.identity = identity;
        string? defaultRole = identity.Value.DefaultRole?.Trim();
        if (String.IsNullOrWhiteSpace(defaultRole) || allowed.Concat(authorityRoles).Any(role => IsDefault(role, defaultRole))
            || allowed.Overlaps(authorityRoles))
            throw new InvalidOperationException("The unconditional default role cannot be managed by provisioning.");
    }

    internal bool Allows(string role)
    {
        string? defaultRole = identity.Value.DefaultRole?.Trim();
        // Recheck mutable host configuration instead of reporting a successful revoke of
        // the role the existing token issuer always adds independently of the Role table.
        return IsCanonical(role) && allowed.Contains(role) && !String.IsNullOrWhiteSpace(defaultRole)
            && !IsDefault(role, defaultRole);
    }

    internal bool AllowsActorAuthority(string role)
    {
        string? defaultRole = identity.Value.DefaultRole?.Trim();
        return IsCanonical(role) && authorityRoles.Contains(role) && !String.IsNullOrWhiteSpace(defaultRole)
            && !IsDefault(role, defaultRole);
    }

    private static bool IsDefault(string role, string defaultRole)
        => String.Equals(role, defaultRole, StringComparison.OrdinalIgnoreCase);

    internal static bool IsCanonical(string? role) => role is { Length: > 0 and <= 80 }
        && role.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '-');
}

internal interface IEntitlementProvisioningActorSource
{
    Task<EntitlementProvisioningActor?> GetAsync(CancellationToken cancellationToken);
}

/// <summary>Authenticate using the service's existing application access-token authority.</summary>
internal sealed class HttpEntitlementProvisioningActorSource(IHttpContextAccessor context,
    PrincipalParser parser, IOptions<IdentityServiceOptions> options) : IEntitlementProvisioningActorSource
{
    public async Task<EntitlementProvisioningActor?> GetAsync(CancellationToken cancellationToken)
    {
        if (context.HttpContext is not { } httpContext)
            return null;
        ClaimsPrincipal? principal = await parser.TryParseAsync(httpContext.Request, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (principal?.Identity?.IsAuthenticated != true)
            return null;
        Claim[] subjects = [.. principal.FindAll(ClaimTypes.Sid)];
        Claim[] applications = [.. principal.FindAll(ClaimTypes.GroupSid)];
        Claim[] resources = [.. principal.FindAll(Niobium.Identity.Constants.ApplicationExchangeResourceClaim)];
        string expected = options.Value.TokenExchangeResource ?? options.Value.AccessTokenAudience;
        if (subjects.Length != 1 || applications.Length != 1 || resources.Length != 1
            || !Guid.TryParse(subjects[0].Value, out Guid subject) || subject == Guid.Empty
            || !Guid.TryParse(applications[0].Value, out Guid application) || application == Guid.Empty
            || String.IsNullOrWhiteSpace(expected) || !String.Equals(resources[0].Value, expected, StringComparison.Ordinal))
            return null;
        return new(application, subject);
    }
}
