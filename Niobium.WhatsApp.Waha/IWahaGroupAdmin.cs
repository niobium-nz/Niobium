namespace Niobium.WhatsApp.Waha
{
    // Separate, opt-in operator capability. Never register it in a capture or sender host.
    // Caller owns the runtime, verifies the account and group authorization, and decides policy.
    public interface IWahaGroupAdmin
    {
        Task VerifyRuntimeAsync(CancellationToken token = default);
        Task<WahaSessionState> GetStatusAsync(CancellationToken token = default);
        Task<IReadOnlyList<WahaGroupParticipant>> ReadParticipantsAsync(string group, CancellationToken token = default);
        Task<IReadOnlyList<WahaGroupJoinRequest>> ReadJoinRequestsAsync(string group, CancellationToken token = default);
        Task<IReadOnlyList<WahaParticipantOutcome>> ApproveJoinRequestsAsync(string group, IReadOnlyList<string> participantIds, CancellationToken token = default);
        Task<IReadOnlyList<WahaParticipantOutcome>> RemoveParticipantsAsync(string group, IReadOnlyList<string> participantIds, CancellationToken token = default);
    }

    public enum WahaParticipantRole { Left, Participant, Admin, SuperAdmin }
    public enum WahaParticipantDecision { Accepted, Denied, Unknown }

    // Opaque vendor IDs. The optional vendor-reported phone JID is not an identity
    // substitute, display name, phone-number inference or authorization.
    public sealed record WahaGroupParticipant(string Id, string? PhoneJid, WahaParticipantRole Role);
    public sealed record WahaGroupJoinRequest(string RequesterId, string? RequesterPhoneJid, string? AddedById,
        string? ParentGroupId, string? RequestMethod, long? RequestedUnixSeconds);

    // Denied means an explicit refusal, not necessarily a permission failure.
    // No result (or malformed/ambiguous identity) remains Unknown, not Accepted.
    public sealed record WahaParticipantOutcome(string RequestedId, string? ProviderId, WahaParticipantDecision Decision,
        int? StatusCode);

    public sealed class WahaGroupAccessException : Exception
    {
        internal WahaGroupAccessException(int statusCode) : base("WAHA group operation was not available.")
            => StatusCode = statusCode;
        public int StatusCode { get; }
    }
}
