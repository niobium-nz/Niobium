namespace Niobium.WhatsApp.Waha;

// Dedicated, explicitly selected owning-runtime capability. No arbitrary
// text, destination chat, participant mutation, link rotation or lifecycle.
public sealed record WahaExistingLinkRequest(string Group,string AccountFingerprint,string ExistingLinkDigest,string MobileNumber)
{ public override string ToString()=>nameof(WahaExistingLinkRequest); }

public enum WahaInvitationEligibility { Unavailable, PermissionDenied, InvalidContact, AlreadyMember, UncertainContact, Eligible }
public sealed record WahaInvitationObservation(WahaInvitationEligibility Eligibility,bool OwningIdentityVerified,bool LinkVerified)
{ public override string ToString()=>nameof(WahaInvitationObservation); }

public enum WahaInvitationOutcome { RefusedBeforeSubmit, Accepted, Unknown }
public sealed record WahaInvitationResult(WahaInvitationOutcome Outcome,string? ReceiptDigest)
{ public override string ToString()=>nameof(WahaInvitationResult); }

public interface IWahaExistingLinkInvitation
{
    Task<WahaInvitationObservation> ObserveAsync(WahaExistingLinkRequest request,CancellationToken token=default);

    // Caller's trusted durable custody/consent recheck runs after the current
    // account/link/contact/group preflight, immediately before the single POST.
    // An unsuccessful check cannot authorize a message. Provider acceptance is
    // not recipient delivery, invitation use or proof of group membership.
    Task<WahaInvitationResult> SubmitOnceAsync(WahaExistingLinkRequest request,
        Func<CancellationToken,Task<bool>> stillAuthorized,CancellationToken token=default);
}
