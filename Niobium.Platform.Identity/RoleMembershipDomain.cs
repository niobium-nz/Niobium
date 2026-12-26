using Niobium.Identity;

namespace Niobium.Platform.Identity;

internal sealed record RoleMembershipState(bool Assigned, string? Version, Guid? LastOperation)
{
    internal bool Proves(Guid operation, bool desired) => LastOperation == operation && Assigned == desired;
}

/// <summary>Owns the existing Role record's conditional membership transitions.</summary>
internal sealed class RoleMembershipDomain(Lazy<IRepository<Role>> repository,
    IEnumerable<IDomainEventHandler<IDomain<Role>>> handlers) : GenericDomain<Role>(repository, handlers)
{
    internal async Task<RoleMembershipState> InspectAsync(EntitlementProvisioningTarget target, CancellationToken cancellationToken)
        => Snapshot(await ReadFreshAsync(target, cancellationToken), target.Role);

    internal async Task<RoleMembershipState?> ApplyAsync(EntitlementProvisioningTarget target, RoleMembershipState expected,
        Guid operation, bool desired, CancellationToken cancellationToken)
    {
        if (operation == Guid.Empty)
            throw new InvalidOperationException("An exact membership operation identity is required.");
        Role? current = await ReadFreshAsync(target, cancellationToken);
        RoleMembershipState state = Snapshot(current, target.Role);
        if (state.Proves(operation, desired))
            return state;
        if (state != expected || state.Assigned == desired)
            return null;

        // Copy rather than mutate an in-memory loaded entity before a conditional write.
        Role proposed = current == null ? new Role { Tenant = target.Application, User = target.Subject } : new Role
        {
            Tenant = current.Tenant, User = current.User, Roles = current.Roles,
            ETag = current.ETag, Timestamp = current.Timestamp, Created = current.Created,
            LastProvisioningOperation = current.LastProvisioningOperation,
        };
        if (desired)
            proposed.AssignRole(target.Role);
        else
            proposed.RemoveRole(target.Role);
        proposed.LastProvisioningOperation = operation;
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            // Explicit domain-level merge preserves unrelated/legacy columns on the existing
            // Role authority model. Never use force/upsert or an unconditional version.
            if (current == null)
                _ = await Repository.CreateAsync([proposed], replaceIfExist: false, cancellationToken: cancellationToken);
            else
                _ = await Repository.UpdateAsync([proposed], preconditionCheck: true, mergeIfExists: true, cancellationToken: cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // A failed response is not definitive rollback. Only exact readback can establish
            // our conditional mutation; unknown or different mutation stays unresolved.
        }
        RoleMembershipState verified = await InspectAsync(target, cancellationToken);
        return verified.Proves(operation, desired) ? verified : null;
    }

    private async Task<Role?> ReadFreshAsync(EntitlementProvisioningTarget target, CancellationToken cancellationToken)
    {
        CheckInitialized();
        if (target.Application == Guid.Empty || target.Subject == Guid.Empty || !EntitlementProvisioningRoleSet.IsCanonical(target.Role)
            || PartitionKey != Role.BuildPartitionKey(target.Application) || RowKey != Role.BuildRowKey(target.Subject)
            || Repository is MemoryCachedRepository<Role>)
            throw new InvalidOperationException("The provisioning role domain requires an exact authoritative noncached key.");
        // Deliberate fresh authority read: never trust GenericDomain's local entity or hash
        // cache for a conditional transition or an uncertain-write receipt.
        Role? current = await Repository.RetrieveAsync(PartitionKey, RowKey, cancellationToken: cancellationToken);
        if (current != null && (current.Tenant != target.Application || current.User != target.Subject
            || String.IsNullOrEmpty(current.ETag) || current.ETag == "*"))
            throw new InvalidOperationException("The authority returned an invalid role record.");
        return current;
    }

    private static RoleMembershipState Snapshot(Role? role, string name)
        => new(role?.GetRoles().Contains(name, StringComparer.Ordinal) == true, role?.ETag, role?.LastProvisioningOperation);
}
