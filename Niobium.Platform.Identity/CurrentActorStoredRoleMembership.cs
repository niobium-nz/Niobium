using Niobium.Identity;

namespace Niobium.Platform.Identity;

/// <summary>
/// A read-only counterpart for product authority policies. Independently binds the requested
/// check to the current validated actor, and checks only an explicitly configured stored role.
/// Access-token role claims and the unconditional default role are not evidence of membership.
/// </summary>
internal sealed class CurrentActorStoredRoleMembership(IEntitlementProvisioningActorSource actors,
    EntitlementProvisioningRoleSet configured, IDomainRepository<RoleMembershipDomain, Role> domains)
    : ICurrentActorStoredRoleMembership
{
    public async Task<CurrentActorStoredRoleOutcome> CheckAsync(EntitlementProvisioningActor expectedActor,
        string role, CancellationToken cancellationToken = default)
    {
        if (expectedActor == null || expectedActor.Application == Guid.Empty || expectedActor.Subject == Guid.Empty
            || !configured.AllowsActorAuthority(role))
            return CurrentActorStoredRoleOutcome.Denied;
        try
        {
            EntitlementProvisioningActor? actor = await actors.GetAsync(cancellationToken);
            if (actor != expectedActor)
                return CurrentActorStoredRoleOutcome.Denied;
            RoleMembershipDomain membership = await domains.GetAsync(Role.BuildPartitionKey(actor.Application),
                Role.BuildRowKey(actor.Subject), forceLoad: true, cancellationToken: cancellationToken);
            RoleMembershipState state = await membership.InspectAsync(new(actor.Application, actor.Subject, role), cancellationToken);
            return state.Assigned ? CurrentActorStoredRoleOutcome.Member : CurrentActorStoredRoleOutcome.NotMember;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return CurrentActorStoredRoleOutcome.Unavailable;
        }
    }
}
