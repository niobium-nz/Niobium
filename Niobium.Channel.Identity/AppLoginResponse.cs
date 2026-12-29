using System.Net;
using Niobium.Identity;

namespace Niobium.Channel.Identity;

/// <summary>Distinct app-scoped response classifications; a candidate is never an accepted assertion or session.</summary>
public enum AppLoginOutcome
{
    InvalidProtocolResponse = 0,
    DeliveryAccepted,
    AuthenticatorPrompt,
    InteractiveAssertionCandidate,
    ExistingBearerValidationCandidate,
    MalformedRequest,
    RejectedCredentials,
    Denied,
    Throttled,
    DependencyUnavailable,
}

/// <summary>Immutable result contract for a future explicitly configured app-login client.</summary>
/// <remarks>The current additive source is structural only. An accepted delivery does not prove receipt or sign-in,
/// and validation of an existing bearer assertion never renews it. An actual transport must separately qualify an
/// interactive assertion before exposing the existing assertion response; the structural result cannot provide it.</remarks>
public sealed class AppLoginResponse
{
    public AppLoginOutcome Outcome { get; }
    public HttpStatusCode StatusCode { get; }
    public AuthenticationKind? RequestedMethod => Outcome switch
    {
        AppLoginOutcome.DeliveryAccepted when StatusCode == HttpStatusCode.Accepted => AuthenticationKind.Email,
        AppLoginOutcome.AuthenticatorPrompt when StatusCode == HttpStatusCode.Forbidden => AuthenticationKind.Authenticator,
        _ => null,
    };

    /// <summary>Reserved existing assertion-transport response; never supplied by the current structural contract.</summary>
    public AccessTokenResponse? AssertionResponse { get; }

    private AppLoginResponse(AppLoginOutcome outcome, HttpStatusCode statusCode)
    {
        Outcome = outcome;
        StatusCode = statusCode;
    }

    // Reuse the one structural classifier. No current path accepts or attaches an assertion value.
    internal static AppLoginResponse FromStructuralEvidence(AppLoginWireShape request, HttpStatusCode statusCode,
        AppLoginAssertionHeaderEvidence header, ReadOnlyMemory<byte> body) =>
        new(AppLoginWireResponse.Classify(request, statusCode, header, body), statusCode);

    public override string ToString() => nameof(AppLoginResponse);
}
