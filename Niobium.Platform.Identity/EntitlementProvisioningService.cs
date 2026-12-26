using Niobium.Identity;

namespace Niobium.Platform.Identity;

/// <summary>
/// Authority-side role membership changes. Uses the existing Role store and an append-only
/// intent ledger. Never creates subjects or defines entitlements. A pending/uncertain operation
/// is not an invitation to overwrite a newer membership.
/// </summary>
internal sealed class EntitlementProvisioningService(IEntitlementProvisioningActorSource actors,
    IEntitlementProvisioningPolicy policy, EntitlementProvisioningRoleSet managedRoles,
    IRepository<Role> roles, IRepository<RoleProvisioningOperation> operations, TimeProvider clock) : IEntitlementProvisioningService
{
    public async Task<EntitlementProvisioningResult> ReadAsync(EntitlementProvisioningTarget target,
        CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeAsync(target, EntitlementProvisioningAction.Read, cancellationToken);
        if (access.Actor == null)
            return new(access.Outcome);
        try
        {
            Role? current = await ReadRoleAsync(target, cancellationToken);
            return new(EntitlementProvisioningOutcome.Read, Assigned: HasRole(current, target.Role), Version: current?.ETag);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new(EntitlementProvisioningOutcome.Unavailable);
        }
    }

    public async Task<EntitlementProvisioningResult> ApplyAsync(EntitlementProvisioningChange change,
        CancellationToken cancellationToken = default)
    {
        if (change == null || change.OperationId == Guid.Empty
            || change.Action is not (EntitlementProvisioningAction.Grant or EntitlementProvisioningAction.Revoke)
            || change.ExpectedVersion is { Length: 0 or > 1024 } or "*")
            return new(EntitlementProvisioningOutcome.Denied);
        var access = await AuthorizeAsync(change.Target, change.Action, cancellationToken);
        if (access.Actor == null)
            return new(access.Outcome);
        Guid actor = access.Actor.Subject;
        if (actor == change.Target.Subject)
            return new(EntitlementProvisioningOutcome.Denied);

        bool intentWritten = false;
        try
        {
            RoleProvisioningOperation? operation = await ReadOperationAsync(change.Target.Application, change.OperationId, cancellationToken);
            bool preparedHere = false;
            if (operation == null)
            {
                RoleProvisioningOperation proposed = new()
                {
                    Application = change.Target.Application,
                    OperationId = change.OperationId,
                    Actor = actor,
                    Subject = change.Target.Subject,
                    Role = change.Target.Role,
                    Action = change.Action,
                    ExpectedVersion = change.ExpectedVersion,
                    Created = clock.GetUtcNow(),
                };
                cancellationToken.ThrowIfCancellationRequested();
                intentWritten = true;
                try
                {
                    _ = await operations.CreateAsync([proposed], replaceIfExist: false, cancellationToken: cancellationToken);
                    preparedHere = true;
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    // A create conflict or unknown response is not permission to change a role.
                    // Read back the exact committed intent, with no blind retry.
                }
                operation = await ReadOperationAsync(change.Target.Application, change.OperationId, cancellationToken);
            }
            else
            {
                intentWritten = true;
            }
            if (operation == null)
                return Uncertain(change);
            if (!Matches(operation, change, actor))
                return new(EntitlementProvisioningOutcome.Conflict, change.OperationId);
            if (operation.ReceiptState != RoleProvisioningReceiptState.Pending)
                return Receipt(operation);

            Role? current = await ReadRoleAsync(change.Target, cancellationToken);
            bool assigned = HasRole(current, change.Target.Role);
            bool desired = change.Action == EntitlementProvisioningAction.Grant;

            if (current?.LastProvisioningOperation == change.OperationId)
                return assigned == desired ? await CompleteAsync(operation, RoleProvisioningReceiptState.Applied, current.ETag, cancellationToken) : Uncertain(change);

            // Do not overwrite the last mutation's only role-row proof before its receipt is
            // durable. Independent source writers are not an alternative authority for this path.
            if (current?.LastProvisioningOperation is Guid previous)
            {
                RoleProvisioningOperation? earlier = await ReadOperationAsync(change.Target.Application, previous, cancellationToken);
                if (earlier == null || earlier.Subject != change.Target.Subject || earlier.ReceiptState != RoleProvisioningReceiptState.Applied
                    || !String.Equals(earlier.ResultVersion, current.ETag, StringComparison.Ordinal))
                    return Uncertain(change);
            }

            if (!String.Equals(current?.ETag, change.ExpectedVersion, StringComparison.Ordinal))
                return preparedHere
                    ? await CompleteAsync(operation, RoleProvisioningReceiptState.Conflict, null, cancellationToken)
                    : Uncertain(change);
            if (assigned == desired)
                return await CompleteAsync(operation, RoleProvisioningReceiptState.NoChange, current?.ETag, cancellationToken);

            // Recheck owning policy immediately before the conditional change, not merely at
            // page load or by reading a long-lived administrator claim.
            access = await AuthorizeAsync(change.Target, change.Action, cancellationToken);
            if (access.Actor?.Subject != actor)
                return Uncertain(change);
            cancellationToken.ThrowIfCancellationRequested();

            Role proposedRole = current ?? new Role { Tenant = change.Target.Application, User = change.Target.Subject };
            if (desired)
                proposedRole.AssignRole(change.Target.Role);
            else
                proposedRole.RemoveRole(change.Target.Role);
            proposedRole.LastProvisioningOperation = change.OperationId;
            try
            {
                if (current == null)
                    _ = await roles.CreateAsync([proposedRole], replaceIfExist: false, cancellationToken: cancellationToken);
                else
                    _ = await roles.UpdateAsync([proposedRole], preconditionCheck: true, mergeIfExists: true, cancellationToken: cancellationToken);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // No provider failure or transport status is definitive evidence of no mutation.
                // Reconcile exact marker and version; an ambiguous result is held, not retried.
            }
            Role? verified = await ReadRoleAsync(change.Target, cancellationToken);
            if (verified?.LastProvisioningOperation != change.OperationId || HasRole(verified, change.Target.Role) != desired)
                return Uncertain(change);
            return await CompleteAsync(operation, RoleProvisioningReceiptState.Applied, verified.ETag, cancellationToken);
        }
        catch (OperationCanceledException) when (intentWritten)
        {
            return Uncertain(change);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return intentWritten ? Uncertain(change) : new(EntitlementProvisioningOutcome.Unavailable);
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
            RoleProvisioningOperation? pending = await ReadOperationAsync(target.Application, operationId, cancellationToken);
            if (pending == null || pending.Subject != target.Subject || !String.Equals(pending.Role, target.Role, StringComparison.Ordinal))
                return new(EntitlementProvisioningOutcome.Denied);
            if (pending.ReceiptState != RoleProvisioningReceiptState.Pending)
                return Receipt(pending);

            Role? current = await ReadRoleAsync(target, cancellationToken);
            bool desired = pending.Action == EntitlementProvisioningAction.Grant;
            if (current?.LastProvisioningOperation != operationId || HasRole(current, target.Role) != desired)
                return new(EntitlementProvisioningOutcome.Uncertain, operationId);

            // The new operator's current role/subject policy is checked separately; the
            // recorded original actor is never replaced. No Role-store write is performed.
            access = await AuthorizeAsync(target, EntitlementProvisioningAction.Reconcile, cancellationToken);
            if (access.Actor?.Subject != reconciler)
                return new(EntitlementProvisioningOutcome.Uncertain, operationId);
            return await CompleteAsync(pending, RoleProvisioningReceiptState.Applied, current.ETag, cancellationToken, reconciler);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A receipt-only reconciliation may have committed. It is safe to request the
            // same exact reconciliation later; never infer failure or overwrite membership.
            return new(EntitlementProvisioningOutcome.Uncertain, operationId);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new(EntitlementProvisioningOutcome.Uncertain, operationId);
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

    private async Task<Role?> ReadRoleAsync(EntitlementProvisioningTarget target, CancellationToken cancellationToken)
    {
        if (roles is MemoryCachedRepository<Role>)
            throw new InvalidOperationException("Provisioning requires an authoritative noncached role repository.");
        Role? current = await roles.RetrieveAsync(Role.BuildPartitionKey(target.Application), Role.BuildRowKey(target.Subject),
            cancellationToken: cancellationToken);
        if (current != null && (current.Tenant != target.Application || current.User != target.Subject || String.IsNullOrEmpty(current.ETag) || current.ETag == "*"))
            throw new InvalidOperationException("The authority returned an invalid role record.");
        return current;
    }

    private async Task<RoleProvisioningOperation?> ReadOperationAsync(Guid application, Guid id, CancellationToken cancellationToken)
    {
        if (operations is MemoryCachedRepository<RoleProvisioningOperation>)
            throw new InvalidOperationException("Provisioning requires an authoritative noncached operation repository.");
        RoleProvisioningOperation? operation = await operations.RetrieveAsync(application.ToString("D"), id.ToString("D"),
            cancellationToken: cancellationToken);
        if (operation != null && (operation.Application != application || operation.OperationId != id || String.IsNullOrEmpty(operation.ETag)
            || operation.ETag == "*" || operation.Actor == Guid.Empty || operation.Subject == Guid.Empty
            || operation.Actor == operation.Subject || !EntitlementProvisioningRoleSet.IsCanonical(operation.Role)
            || operation.Action is not (EntitlementProvisioningAction.Grant or EntitlementProvisioningAction.Revoke)
            || operation.ExpectedVersion is { Length: 0 or > 1024 } or "*" || !operation.Created.HasValue
            || !ValidReceipt(operation)))
            throw new InvalidOperationException("The authority returned an invalid provisioning operation.");
        return operation;
    }

    private static bool ValidReceipt(RoleProvisioningOperation operation)
    {
        bool repair = operation.ReconciledBy.HasValue || operation.ReconciledAt.HasValue;
        if (repair && (operation.ReceiptState != RoleProvisioningReceiptState.Applied || !operation.ReconciledBy.HasValue || !operation.ReconciledAt.HasValue
            || operation.ReconciledBy == Guid.Empty || operation.ReconciledBy == operation.Subject))
            return false;
        return operation.ReceiptState switch
        {
            RoleProvisioningReceiptState.Pending => !operation.CompletedAt.HasValue && operation.ResultVersion == null,
            RoleProvisioningReceiptState.Applied => operation.CompletedAt.HasValue && !String.IsNullOrEmpty(operation.ResultVersion) && operation.ResultVersion != "*",
            RoleProvisioningReceiptState.NoChange => operation.CompletedAt.HasValue && operation.ResultVersion is not ("" or "*"),
            RoleProvisioningReceiptState.Conflict => operation.CompletedAt.HasValue && operation.ResultVersion == null,
            _ => false,
        };
    }

    private async Task<EntitlementProvisioningResult> CompleteAsync(RoleProvisioningOperation operation, RoleProvisioningReceiptState state,
        string? version, CancellationToken cancellationToken, Guid? reconciler = null)
    {
        operation.ReceiptState = state;
        operation.ResultVersion = version;
        operation.CompletedAt = clock.GetUtcNow();
        if (reconciler.HasValue)
        {
            operation.ReconciledBy = reconciler;
            operation.ReconciledAt = operation.CompletedAt;
        }
        try
        {
            _ = await operations.UpdateAsync([operation], preconditionCheck: true, mergeIfExists: true, cancellationToken: cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Confirmation requires actual persisted receipt, not a successful in-memory edit.
        }
        RoleProvisioningOperation? stored = await ReadOperationAsync(operation.Application, operation.OperationId, cancellationToken);
        return stored != null && stored.ReceiptState == state && SameIntent(stored, operation)
            && String.Equals(stored.ResultVersion, version, StringComparison.Ordinal)
            ? Receipt(stored) : new(EntitlementProvisioningOutcome.Uncertain, operation.OperationId);
    }

    private static bool HasRole(Role? current, string role)
        => current?.GetRoles().Contains(role, StringComparer.Ordinal) == true;

    private static bool Matches(RoleProvisioningOperation operation, EntitlementProvisioningChange change, Guid actor)
        => operation.Application == change.Target.Application && operation.OperationId == change.OperationId
            && operation.Actor == actor && operation.Subject == change.Target.Subject
            && String.Equals(operation.Role, change.Target.Role, StringComparison.Ordinal)
            && operation.Action == change.Action
            && String.Equals(operation.ExpectedVersion, change.ExpectedVersion, StringComparison.Ordinal);

    private static bool SameIntent(RoleProvisioningOperation one, RoleProvisioningOperation two)
        => one.Application == two.Application && one.OperationId == two.OperationId && one.Actor == two.Actor
            && one.Subject == two.Subject && String.Equals(one.Role, two.Role, StringComparison.Ordinal)
            && one.Action == two.Action && String.Equals(one.ExpectedVersion, two.ExpectedVersion, StringComparison.Ordinal);

    private static EntitlementProvisioningResult Receipt(RoleProvisioningOperation operation)
        => operation.ReceiptState switch
        {
            RoleProvisioningReceiptState.Applied => new(EntitlementProvisioningOutcome.Applied, operation.OperationId,
                operation.Action == EntitlementProvisioningAction.Grant, operation.ResultVersion),
            RoleProvisioningReceiptState.NoChange => new(EntitlementProvisioningOutcome.AlreadyInState, operation.OperationId,
                operation.Action == EntitlementProvisioningAction.Grant, operation.ResultVersion),
            RoleProvisioningReceiptState.Conflict => new(EntitlementProvisioningOutcome.Conflict, operation.OperationId),
            _ => new(EntitlementProvisioningOutcome.Uncertain, operation.OperationId),
        };

    private static EntitlementProvisioningResult Uncertain(EntitlementProvisioningChange change)
        => new(EntitlementProvisioningOutcome.Uncertain, change.OperationId);
}
