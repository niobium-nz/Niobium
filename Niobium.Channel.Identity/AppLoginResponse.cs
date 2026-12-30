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
    InteractiveAssertionVerified,
    ExistingBearerValidated,
}

/// <summary>An app-scoped response. Only a verified interactive assertion carries a credential.</summary>
/// <remarks>Delivery and method prompts establish no session. Validation of an existing bearer never renews it.</remarks>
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

    private readonly string? assertion;

    /// <summary>A fresh snapshot for the existing assertion consumer. Never log or serialize this credential.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public AccessTokenResponse? AssertionResponse => assertion is null ? null : new() { StatusCode = StatusCode, Token = assertion };

    private AppLoginResponse(AppLoginOutcome outcome, HttpStatusCode statusCode, string? assertion = null)
    {
        this.assertion = assertion;
        Outcome = outcome;
        StatusCode = statusCode;
    }

    internal static AppLoginResponse Invalid(HttpStatusCode status) => new(AppLoginOutcome.InvalidProtocolResponse, status);
    internal static AppLoginResponse Verified(string assertion) => new(AppLoginOutcome.InteractiveAssertionVerified, HttpStatusCode.OK, assertion);
    internal static AppLoginResponse Validated() => new(AppLoginOutcome.ExistingBearerValidated, HttpStatusCode.NoContent);

    // Structural evidence alone never provides a token.
    internal static AppLoginResponse FromStructuralEvidence(AppLoginWireShape request, HttpStatusCode statusCode,
        AppLoginAssertionHeaderEvidence header, ReadOnlyMemory<byte> body) =>
        new(AppLoginWireResponse.Classify(request, statusCode, header, body), statusCode);

    public override string ToString() => nameof(AppLoginResponse);
}
