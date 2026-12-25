namespace Niobium.Channel.Identity
{
    /// <summary>A nonchallenge authentication method obtains an Identity assertion.
    /// It cannot issue application grants or establish a session by itself.</summary>
    public interface IIdentityAssertionClient<in TCredential>
    {
        Task<AccessTokenResponse> AuthenticateAsync(TCredential credential, CancellationToken cancellationToken = default);
    }
}
