namespace Niobium.Platform.Identity
{
    /// <summary>
    /// Optional single adapter to the host's existing application registration/eligibility check.
    /// Called only after the assertion has been verified for a registered application.
    /// It cannot add roles, claims, grants or issue a token.
    /// </summary>
    public interface ITokenExchangeEligibility
    {
        Task<TokenExchangeEligibility> CheckAsync(Guid tenant, Guid user, CancellationToken cancellationToken);
    }

    public enum TokenExchangeEligibility
    {
        Denied = 0,
        Eligible,
        RegistrationRequired,
        Unavailable,
    }
}
