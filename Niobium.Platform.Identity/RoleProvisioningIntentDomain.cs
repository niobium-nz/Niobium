using Niobium.Identity;

namespace Niobium.Platform.Identity;

internal sealed record RoleProvisioningIntent(Guid Application, Guid OperationId, Guid Actor, Guid Subject,
    string Role, EntitlementProvisioningAction Action, string? ExpectedVersion,
    RoleProvisioningReceiptState State, string? ResultVersion)
{
    internal bool MatchesTarget(EntitlementProvisioningTarget target)
        => Application == target.Application && Subject == target.Subject && String.Equals(Role, target.Role, StringComparison.Ordinal);

    internal bool DesiredMembership => Action == EntitlementProvisioningAction.Grant;

    internal EntitlementProvisioningResult DescribeReceipt() => State switch
    {
        RoleProvisioningReceiptState.Applied => new(EntitlementProvisioningOutcome.Applied, OperationId, DesiredMembership, ResultVersion),
        RoleProvisioningReceiptState.NoChange => new(EntitlementProvisioningOutcome.AlreadyInState, OperationId, DesiredMembership, ResultVersion),
        RoleProvisioningReceiptState.Conflict => new(EntitlementProvisioningOutcome.Conflict, OperationId),
        _ => new(EntitlementProvisioningOutcome.Uncertain, OperationId),
    };
}

internal sealed record RoleProvisioningPreparation(RoleProvisioningIntent? Intent, bool PreparedHere, EntitlementProvisioningOutcome Failure);

/// <summary>Owns create-only intent and typed conditional receipt transitions in the private ledger.</summary>
internal sealed class RoleProvisioningIntentDomain(Lazy<IRepository<RoleProvisioningOperation>> repository,
    IEnumerable<IDomainEventHandler<IDomain<RoleProvisioningOperation>>> handlers, TimeProvider clock)
    : GenericDomain<RoleProvisioningOperation>(repository, handlers)
{
    internal async Task<RoleProvisioningIntent?> InspectAsync(Guid application, Guid id, CancellationToken cancellationToken)
    {
        RoleProvisioningOperation? operation = await ReadFreshAsync(application, id, cancellationToken);
        return operation == null ? null : Snapshot(operation);
    }

    internal async Task<RoleProvisioningPreparation> PrepareAsync(EntitlementProvisioningChange change, Guid actor,
        CancellationToken cancellationToken)
    {
        if (actor == Guid.Empty || actor == change.Target.Subject || !ValidMutation(change))
            return new(null, false, EntitlementProvisioningOutcome.Denied);
        RoleProvisioningOperation? existing;
        try
        {
            existing = await ReadFreshAsync(change.Target.Application, change.OperationId, cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new(null, false, EntitlementProvisioningOutcome.Unavailable);
        }
        bool preparedHere = false;
        if (existing == null)
        {
            RoleProvisioningOperation proposed = new()
            {
                Application = change.Target.Application, OperationId = change.OperationId, Actor = actor,
                Subject = change.Target.Subject, Role = change.Target.Role, Action = change.Action,
                ExpectedVersion = change.ExpectedVersion, Created = clock.GetUtcNow(),
            };
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                try
                {
                    _ = await Repository.CreateAsync([proposed], replaceIfExist: false, cancellationToken: cancellationToken);
                    preparedHere = true;
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    // Unknown or conflict: require actual exact intent instead of replaying.
                }
                existing = await ReadFreshAsync(change.Target.Application, change.OperationId, cancellationToken);
            }
            catch (Exception)
            {
                // Submission/receipt might be committed, including cancellation after start.
                return new(null, false, EntitlementProvisioningOutcome.Uncertain);
            }
        }
        if (existing == null)
            return new(null, false, EntitlementProvisioningOutcome.Uncertain);
        RoleProvisioningIntent intent = Snapshot(existing);
        if (intent.Actor != actor || !intent.MatchesTarget(change.Target) || intent.Action != change.Action
            || !String.Equals(intent.ExpectedVersion, change.ExpectedVersion, StringComparison.Ordinal))
            return new(null, false, EntitlementProvisioningOutcome.Conflict);
        return new(intent, preparedHere, EntitlementProvisioningOutcome.Read);
    }

    internal async Task<EntitlementProvisioningResult> CompleteAsync(RoleProvisioningIntent intent,
        RoleProvisioningReceiptState state, string? version, CancellationToken cancellationToken, Guid? reconciler = null)
    {
        RoleProvisioningOperation? current = await ReadFreshAsync(intent.Application, intent.OperationId, cancellationToken);
        if (current == null || !SameIntent(Snapshot(current), intent))
            return Uncertain(intent.OperationId);
        if (current.ReceiptState != RoleProvisioningReceiptState.Pending)
            return current.ReceiptState == state && String.Equals(current.ResultVersion, version, StringComparison.Ordinal)
                ? Snapshot(current).DescribeReceipt() : Uncertain(intent.OperationId);

        RoleProvisioningOperation proposed = Copy(current);
        proposed.ReceiptState = state;
        proposed.ResultVersion = version;
        proposed.CompletedAt = clock.GetUtcNow();
        if (reconciler.HasValue)
        {
            proposed.ReconciledBy = reconciler;
            proposed.ReconciledAt = proposed.CompletedAt;
        }
        if (state == RoleProvisioningReceiptState.Pending || !ValidReceipt(proposed))
            return Uncertain(intent.OperationId);
        try
        {
            // Preserve additive ledger metadata; this is an exact ETag transition, not an upsert.
            _ = await Repository.UpdateAsync([proposed], preconditionCheck: true, mergeIfExists: true, cancellationToken: cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Verify durable receipt below, not the result of in-memory mutation.
        }
        RoleProvisioningOperation? committed = await ReadFreshAsync(intent.Application, intent.OperationId, cancellationToken);
        return committed != null && SameIntent(Snapshot(committed), intent) && committed.ReceiptState == state
            && String.Equals(committed.ResultVersion, version, StringComparison.Ordinal)
            ? Snapshot(committed).DescribeReceipt() : Uncertain(intent.OperationId);
    }

    internal static bool ValidMutation(EntitlementProvisioningChange? change)
        => change != null && change.OperationId != Guid.Empty && change.Target != null
            && change.Target.Application != Guid.Empty && change.Target.Subject != Guid.Empty
            && EntitlementProvisioningRoleSet.IsCanonical(change.Target.Role)
            && change.Action is EntitlementProvisioningAction.Grant or EntitlementProvisioningAction.Revoke
            && change.ExpectedVersion is not ({ Length: 0 or > 1024 } or "*");

    private async Task<RoleProvisioningOperation?> ReadFreshAsync(Guid application, Guid id, CancellationToken cancellationToken)
    {
        CheckInitialized();
        if (application == Guid.Empty || id == Guid.Empty || PartitionKey != RoleProvisioningOperation.BuildPartitionKey(application)
            || RowKey != RoleProvisioningOperation.BuildRowKey(id)
            || Repository is MemoryCachedRepository<RoleProvisioningOperation>)
            throw new InvalidOperationException("The provisioning intent domain requires an exact authoritative noncached key.");
        RoleProvisioningOperation? operation = await Repository.RetrieveAsync(PartitionKey, RowKey, cancellationToken: cancellationToken);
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

    private static RoleProvisioningIntent Snapshot(RoleProvisioningOperation operation)
        => new(operation.Application, operation.OperationId, operation.Actor, operation.Subject, operation.Role,
            operation.Action, operation.ExpectedVersion, operation.ReceiptState, operation.ResultVersion);

    private static RoleProvisioningOperation Copy(RoleProvisioningOperation row) => new()
    {
        Application = row.Application, OperationId = row.OperationId, ETag = row.ETag,
        Created = row.Created, Timestamp = row.Timestamp, Actor = row.Actor, Subject = row.Subject,
        Role = row.Role, Action = row.Action, ExpectedVersion = row.ExpectedVersion,
        ReceiptState = row.ReceiptState, ResultVersion = row.ResultVersion, CompletedAt = row.CompletedAt,
        ReconciledBy = row.ReconciledBy, ReconciledAt = row.ReconciledAt,
    };

    private static bool SameIntent(RoleProvisioningIntent one, RoleProvisioningIntent two)
        => one.Application == two.Application && one.OperationId == two.OperationId && one.Actor == two.Actor
            && one.Subject == two.Subject && String.Equals(one.Role, two.Role, StringComparison.Ordinal)
            && one.Action == two.Action && String.Equals(one.ExpectedVersion, two.ExpectedVersion, StringComparison.Ordinal);

    private static EntitlementProvisioningResult Uncertain(Guid operationId) => new(EntitlementProvisioningOutcome.Uncertain, operationId);
}
