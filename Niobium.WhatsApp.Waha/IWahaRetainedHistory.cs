namespace Niobium.WhatsApp.Waha
{
    public enum WahaRetainedKind { Text, MediaUnavailable, Unsupported, Unverified }

    public sealed record WahaRetainedEntry(string? ProviderMessageId, DateTimeOffset? Timestamp,
        string? Text, WahaRetainedKind Kind)
    {
        public override string ToString() => "WahaRetainedEntry";
    }

    // A retained page is an unstable memory listing, not a complete or durable
    // upstream history window. Even an empty/short response cannot prove end.
    public sealed record WahaRetainedPage(int Offset, int RequestedLimit, IReadOnlyList<WahaRetainedEntry> Entries);
    public sealed record WahaOutboundHistoryEvidence(int InspectedEntries, bool ExactIdentityFound);

    public interface IWahaRetainedReaderHistory
    {
        Task<WahaRetainedPage> ReadInboundAsync(string group, string accountFingerprint,
            DateTimeOffset fromInclusive, DateTimeOffset throughExclusive, int offset, int limit,
            CancellationToken token = default);
    }

    // Separate opt-in sender-side proof. No returned message content or raw IDs.
    public interface IWahaRetainedTargetHistory
    {
        Task<WahaOutboundHistoryEvidence> ReadKnownOutboundAsync(string group, string accountFingerprint,
            string expectedProviderIdentitySha256, DateTimeOffset fromInclusive, DateTimeOffset throughExclusive,
            int limit, CancellationToken token = default);
    }
}
