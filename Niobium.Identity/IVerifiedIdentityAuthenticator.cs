namespace Niobium.Identity
{
    /// <summary>Completes a login with an assertion acquired from Identity, without replaying the login credential.</summary>
    public interface IVerifiedIdentityAuthenticator : IAuthenticator
    {
        Task<LoginResult> CompleteLoginAsync(string identityAssertion, bool remember, CancellationToken cancellationToken = default);
    }
}
