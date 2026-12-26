namespace Niobium.Profile;

/// <summary>Authoritative, uncached profile operation outcomes.</summary>
public enum ProfileOutcome
{
    Found,
    Missing,
    Created,
    Conflict,
    AccessDenied,
    Rejected,
    InvalidResponse,
    Unavailable,
    Uncertain,
}

public sealed record ProfileReadResult<T>(ProfileOutcome Outcome, T? Profile = null) where T : class, IProfile;

/// <summary>
/// Fresh, identity-bound reads and create-if-absent. Product eligibility and validation
/// remain owned by the consuming domain. An uncertain write requires reconciliation.
/// </summary>
public interface IAuthoritativeProfileService<T> where T : class, IProfile
{
    Task<ProfileReadResult<T>> ReadAuthoritativeAsync(Guid tenant, Guid user, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends the service's registration payload under a conditional create. The profile authority
    /// owns the schema and persistence keys; the caller may not replace a pre-existing profile.
    /// </summary>
    Task<ProfileOutcome> CreateIfAbsentAsync<TRegistration>(Guid tenant, Guid user, TRegistration registration,
        CancellationToken cancellationToken = default) where TRegistration : class;
}
