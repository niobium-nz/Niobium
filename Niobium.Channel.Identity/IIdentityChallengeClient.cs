using Niobium.Identity;

namespace Niobium.Channel.Identity
{
    /// <summary>A selected challenge method acquires an Identity assertion, not application grants.
    /// Its types may differ from those of other authentication methods. The common authenticator
    /// establishes session state only through the shared assertion exchange.</summary>
    public interface IIdentityChallengeClient<in TSubject, TChallenge, in TCredential>
    {
        AuthenticationKind Kind { get; }
        Task<TChallenge> BeginAsync(TSubject subject, CancellationToken cancellationToken = default);
        Task<AccessTokenResponse> RedeemAsync(TCredential credential, CancellationToken cancellationToken = default);
    }
}
