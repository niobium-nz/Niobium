namespace Niobium.Messaging
{
    /// <summary>Optional read-only inspection of a single trusted, composition-bound dead-letter
    /// destination. No acquire, settle, delete, or replay capability is implied.</summary>
    public interface IDeadLetterInspector
    {
        /// <summary>Logical destination selected and authorized at composition, not a provider address.</summary>
        string Destination { get; }

        /// <summary>Reads one bounded page. A null continuation starts a new scan.
        /// Retain the returned continuation exactly; it is opaque and destination-bound.
        /// An empty page ends the current observation, not proof that no more messages
        /// can appear. Even a short nonempty page may have a continuation.</summary>
        Task<DeadLetterPage> PeekAsync(string? continuation, int maximumMessages, CancellationToken cancellationToken = default);
    }

    /// <summary>Raw provider evidence. Never log or expose body, reason, or identifiers to unauthorized
    /// callers. EvidenceId identifies the observed delivery within its source, not a business identity.</summary>
    public sealed record DeadLetterMessage(string EvidenceId, string MessageIdSha256,
        ReadOnlyMemory<byte> Body, int BodyLength, bool BodyOmitted, string? Reason, int? DeliveryCount)
    {
        public override string ToString() => nameof(DeadLetterMessage);
    }

    public sealed record DeadLetterPage(IReadOnlyList<DeadLetterMessage> Messages, string? Continuation)
    {
        public override string ToString() => nameof(DeadLetterPage);
    }
}
