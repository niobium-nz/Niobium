using Niobium.Identity;

namespace Niobium.Channel.Identity;

/// <summary>Additive typed interactive app-login client contract, distinct from the existing scalar authenticator.</summary>
/// <remarks>The client must select its registered app and origin through established configuration, not this request.
/// Existing bearer validation is a separate bodyless operation on <see cref="AppLoginClient"/>.
/// Only a verified interactive assertion can be submitted for a separate token exchange.</remarks>
public interface IAppLoginClient
{
    Task<AppLoginResponse> AuthenticateAsync(AppLoginRequest request, CancellationToken cancellationToken = default);
}
