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

/// <summary>Business-field spelling required by the registered Profile authority.</summary>
public enum ProfileRegistrationFieldNames
{
    /// <summary>Existing Web JSON default (explicit JSON property attributes still apply).</summary>
    CamelCase,
    /// <summary>Preserve declared DTO member names (including explicit JSON property attributes).</summary>
    DeclaredMemberNames,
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

    /// <summary>
    /// Selects an authority-defined registration spelling without changing the transport or mutation contract.
    /// Cancellation is explicit to keep the original four-argument call unambiguous.
    /// Legacy custom implementations support only the original camelCase format and must reject other choices.
    /// </summary>
    Task<ProfileOutcome> CreateIfAbsentAsync<TRegistration>(Guid tenant, Guid user, TRegistration registration,
        ProfileRegistrationFieldNames fieldNames, CancellationToken cancellationToken) where TRegistration : class
        => fieldNames == ProfileRegistrationFieldNames.CamelCase
            ? CreateIfAbsentAsync(tenant, user, registration, cancellationToken)
            : Task.FromResult(ProfileOutcome.Rejected);
}
