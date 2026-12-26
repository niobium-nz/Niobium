using Niobium.Identity;

namespace Niobium.Platform.Identity;

/// <summary>
/// Authority-side coordinator. Policy authenticates/authorizes the current actor; rich
/// domains own each record's invariants and persistence. Cross-record ordering is explicit:
/// durable intent, conditional membership, then durable receipt, with well-defined recovery.
/// </summary>
internal sealed class EntitlementProvisioningService(IEntitlementProvisioningActorSource actors,
    IEntitlementProvisioningPolicy policy, EntitlementProvisioningRoleSet managedRoles,
    IDomainRepository<RoleMembershipDomain, Role> roles,
    IDomainRepository<RoleProvisioningIntentDomain, RoleProvisioningOperation> operations)
    : IEntitlementProvisioningService, IFlow
{
    public async Task<EntitlementProvisioningResult> ReadAsync(EntitlementProvisioningTarget target,
        CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeAsync(target, EntitlementProvisioningAction.Read, cancellationToken);
        if (access.Actor == null)
            return new(access.Outcome);
        try
        {
            RoleMembershipDomain domain = await RoleDomainAsync(target, cancellationToken);
            RoleMembershipState current = await domain.InspectAsync(target, cancellationToken);
            return new(EntitlementProvisioningOutcome.Read, Assigned: current.Assigned, Version: current.Version);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new(EntitlementProvisioningOutcome.Unavailable);
        }
    }

    public async Task<EntitlementProvisioningResult> ApplyAsync(EntitlementProvisioningChange change,
        CancellationToken cancellationToken = default)
    {
        if (!RoleProvisioningIntentDomain.ValidMutation(change))
            return new(EntitlementProvisioningOutcome.Denied);
        var access = await AuthorizeAsync(change.Target, change.Action, cancellationToken);
        if (access.Actor == null)
            return new(access.Outcome);
        Guid actor = access.Actor.Subject;
        if (actor == change.Target.Subject)
            return new(EntitlementProvisioningOutcome.Denied);

        bool intentReady = false;
        try
        {
            RoleProvisioningIntentDomain intentDomain = await IntentDomainAsync(change.Target.Application, change.OperationId, cancellationToken);
            RoleProvisioningPreparation prepared = await intentDomain.PrepareAsync(change, actor, cancellationToken);
            if (prepared.Intent == null)
                return new(prepared.Failure, prepared.Failure is EntitlementProvisioningOutcome.Conflict or EntitlementProvisioningOutcome.Uncertain
                    ? change.OperationId : null);
            RoleProvisioningIntent intent = prepared.Intent;
            intentReady = true;
            if (intent.State != RoleProvisioningReceiptState.Pending)
                return intent.DescribeReceipt();

            RoleMembershipDomain membership = await RoleDomainAsync(change.Target, cancellationToken);
            RoleMembershipState current = await membership.InspectAsync(change.Target, cancellationToken);
            bool desired = intent.DesiredMembership;
            if (current.LastOperation == change.OperationId)
                return current.Proves(change.OperationId, desired)
                    ? await intentDomain.CompleteAsync(intent, RoleProvisioningReceiptState.Applied, current.Version, cancellationToken)
                    : Uncertain(change.OperationId);

            // The previous domain's exact receipt must be durable before overwriting the Role
            // marker that proves its mutation. This cross-domain fence is not a transaction.
            if (current.LastOperation is Guid previous)
            {
                RoleProvisioningIntentDomain earlierDomain = await IntentDomainAsync(change.Target.Application, previous, cancellationToken);
                RoleProvisioningIntent? earlier = await earlierDomain.InspectAsync(change.Target.Application, previous, cancellationToken);
                if (earlier == null || earlier.Subject != change.Target.Subject || earlier.State != RoleProvisioningReceiptState.Applied
                    || !String.Equals(earlier.ResultVersion, current.Version, StringComparison.Ordinal))
                    return Uncertain(change.OperationId);
            }

            if (!String.Equals(current.Version, intent.ExpectedVersion, StringComparison.Ordinal))
                return prepared.PreparedHere
                    ? await intentDomain.CompleteAsync(intent, RoleProvisioningReceiptState.Conflict, null, cancellationToken)
                    : Uncertain(change.OperationId);
            if (current.Assigned == desired)
                return await intentDomain.CompleteAsync(intent, RoleProvisioningReceiptState.NoChange, current.Version, cancellationToken);

            // The owning product policy must re-establish current authority immediately
            // before a meaningful conditional domain transition.
            access = await AuthorizeAsync(change.Target, change.Action, cancellationToken);
            if (access.Actor?.Subject != actor)
                return Uncertain(change.OperationId);
            RoleMembershipState? verified = await membership.ApplyAsync(change.Target, current, change.OperationId, desired, cancellationToken);
            return verified != null
                ? await intentDomain.CompleteAsync(intent, RoleProvisioningReceiptState.Applied, verified.Version, cancellationToken)
                : Uncertain(change.OperationId);
        }
        catch (OperationCanceledException) when (intentReady)
        {
            return Uncertain(change.OperationId);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return intentReady ? Uncertain(change.OperationId) : new(EntitlementProvisioningOutcome.Unavailable);
        }
    }

    public async Task<EntitlementProvisioningResult> ReconcileAsync(EntitlementProvisioningTarget target, Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (operationId == Guid.Empty)
            return new(EntitlementProvisioningOutcome.Denied);
        var access = await AuthorizeAsync(target, EntitlementProvisioningAction.Reconcile, cancellationToken);
        if (access.Actor == null || access.Actor.Subject == target.Subject)
            return new(access.Actor == null ? access.Outcome : EntitlementProvisioningOutcome.Denied);
        Guid reconciler = access.Actor.Subject;
        try
        {
            RoleProvisioningIntentDomain intentDomain = await IntentDomainAsync(target.Application, operationId, cancellationToken);
            RoleProvisioningIntent? intent = await intentDomain.InspectAsync(target.Application, operationId, cancellationToken);
            if (intent == null || !intent.MatchesTarget(target))
                return new(EntitlementProvisioningOutcome.Denied);
            if (intent.State != RoleProvisioningReceiptState.Pending)
                return intent.DescribeReceipt();

            RoleMembershipDomain membership = await RoleDomainAsync(target, cancellationToken);
            RoleMembershipState current = await membership.InspectAsync(target, cancellationToken);
            if (!current.Proves(operationId, intent.DesiredMembership))
                return Uncertain(operationId);
            access = await AuthorizeAsync(target, EntitlementProvisioningAction.Reconcile, cancellationToken);
            if (access.Actor?.Subject != reconciler)
                return Uncertain(operationId);
            // Receipt-only domain operation; cannot mutate the membership domain.
            return await intentDomain.CompleteAsync(intent, RoleProvisioningReceiptState.Applied, current.Version, cancellationToken, reconciler);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Uncertain(operationId);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return Uncertain(operationId);
        }
    }

    private async Task<(EntitlementProvisioningActor? Actor, EntitlementProvisioningOutcome Outcome)> AuthorizeAsync(
        EntitlementProvisioningTarget target, EntitlementProvisioningAction action, CancellationToken cancellationToken)
    {
        if (target == null || target.Application == Guid.Empty || target.Subject == Guid.Empty || !managedRoles.Allows(target.Role))
            return (null, EntitlementProvisioningOutcome.Denied);
        try
        {
            EntitlementProvisioningActor? actor = await actors.GetAsync(cancellationToken);
            if (actor == null || actor.Application != target.Application || actor.Subject == Guid.Empty)
                return (null, EntitlementProvisioningOutcome.Denied);
            EntitlementProvisioningDecision decision = await policy.AuthorizeAsync(actor, target, action, cancellationToken);
            return decision switch
            {
                EntitlementProvisioningDecision.Allowed => (actor, EntitlementProvisioningOutcome.Read),
                EntitlementProvisioningDecision.Unavailable => (null, EntitlementProvisioningOutcome.Unavailable),
                _ => (null, EntitlementProvisioningOutcome.Denied),
            };
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return (null, EntitlementProvisioningOutcome.Unavailable);
        }
    }

    private Task<RoleMembershipDomain> RoleDomainAsync(EntitlementProvisioningTarget target, CancellationToken cancellationToken)
        => roles.GetAsync(Role.BuildPartitionKey(target.Application), Role.BuildRowKey(target.Subject),
            forceLoad: true, cancellationToken: cancellationToken);

    private Task<RoleProvisioningIntentDomain> IntentDomainAsync(Guid application, Guid id, CancellationToken cancellationToken)
        => operations.GetAsync(RoleProvisioningOperation.BuildPartitionKey(application),
            RoleProvisioningOperation.BuildRowKey(id), forceLoad: true, cancellationToken: cancellationToken);

    private static EntitlementProvisioningResult Uncertain(Guid operationId) => new(EntitlementProvisioningOutcome.Uncertain, operationId);
}
