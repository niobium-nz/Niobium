namespace Niobium.Identity;

/// <summary>An existing subject and precisely scoped application role.</summary>
public sealed record EntitlementProvisioningTarget(Guid Application, Guid Subject, string Role);

/// <summary>Actor extracted by the host's authenticated authority, never supplied by a browser form.</summary>
public sealed record EntitlementProvisioningActor(Guid Application, Guid Subject);

public enum EntitlementProvisioningAction
{
    Read = 0,
    Grant = 1,
    Revoke = 2,
    Reconcile = 3,
}

public enum EntitlementProvisioningDecision
{
    Denied,
    Allowed,
    Unavailable,
}

public enum EntitlementProvisioningOutcome
{
    Denied,
    Unavailable,
    Read,
    Applied,
    AlreadyInState,
    Conflict,
    Uncertain,
}

/// <summary>
/// The owning application verifies the actor's current administrative authority, the precise
/// operation and role, and the existing target's active membership for new changes. Readback-only
/// reconciliation is separately authorized for an existing historical target. No default allow policy.
/// </summary>
public interface IEntitlementProvisioningPolicy
{
    Task<EntitlementProvisioningDecision> AuthorizeAsync(EntitlementProvisioningActor actor,
        EntitlementProvisioningTarget target, EntitlementProvisioningAction action, CancellationToken cancellationToken);
}

/// <summary>Fresh explicit stored-role membership of the exact current authenticated actor.</summary>
public enum CurrentActorStoredRoleOutcome
{
    Denied,
    NotMember,
    Member,
    Unavailable,
}

/// <summary>
/// Owning policies can verify a configured administrative stored role without raw Role-table
/// access or trusting an older token's role claims. This cannot enumerate roles, query other
/// subjects, assign membership or mint tokens.
/// </summary>
public interface ICurrentActorStoredRoleMembership
{
    Task<CurrentActorStoredRoleOutcome> CheckAsync(EntitlementProvisioningActor expectedActor, string role,
        CancellationToken cancellationToken = default);
}

public sealed record EntitlementProvisioningChange(Guid OperationId, EntitlementProvisioningTarget Target,
    EntitlementProvisioningAction Action, string? ExpectedVersion);

/// <summary>
/// Sanitized operation result. Null version on a successful read denotes an absent role row;
/// a non-null version is an opaque precondition, not a privilege token. Mutation receipts
/// describe the historical operation, not current membership; read again for current state.
/// </summary>
public sealed record EntitlementProvisioningResult(EntitlementProvisioningOutcome Outcome,
    Guid? OperationId = null, bool? Assigned = null, string? Version = null);

/// <summary>
/// Opt-in server-side administration of explicitly allowed existing authority roles.
/// Implementations authenticate the current actor; no caller-supplied principal, no automatic
/// grants, and no guarantee of immediate revocation of an already issued access token.
/// </summary>
public interface IEntitlementProvisioningService
{
    Task<EntitlementProvisioningResult> ReadAsync(EntitlementProvisioningTarget target, CancellationToken cancellationToken = default);
    Task<EntitlementProvisioningResult> ApplyAsync(EntitlementProvisioningChange change, CancellationToken cancellationToken = default);

    /// <summary>
    /// A currently authorized operator may repair only the pending durable receipt of
    /// an exact previously committed change. It never assigns or removes membership.
    /// </summary>
    Task<EntitlementProvisioningResult> ReconcileAsync(EntitlementProvisioningTarget target, Guid operationId,
        CancellationToken cancellationToken = default);
}
