using Niobium.Identity;

namespace Niobium.Channel.Identity;

/// <summary>Additive typed interactive app-login client contract, distinct from the existing scalar authenticator.</summary>
/// <remarks>The client must select its registered app and origin through established configuration, not this request.
/// This contract is not registered or implemented by the held structural source. Existing bearer validation is
/// a separate bodyless operation, not an interactive request or a renewal.</remarks>
public interface IAppLoginClient
{
    Task<AppLoginResponse> AuthenticateAsync(AppLoginRequest request, CancellationToken cancellationToken = default);
}
