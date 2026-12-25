namespace Niobium.SNS
{
    public enum SocialChannel { Facebook = 1, WhatsApp = 2 }

    [Flags]
    public enum SocialFeatures
    {
        None = 0, PublicFeed = 1, InboundEvent = 2, MediaDownload = 4, SendText = 8, SendImage = 16
    }

    /// <summary>One selected runtime or reader, configured and authorized by the host.
    /// Support is advertised by the actual registration, not inferred from channel names.</summary>
    public interface ISocialCapability
    {
        SocialChannel Channel { get; }
        SocialFeatures Features { get; }
    }

    /// <summary>Opaque channel address. Its owning runtime/account is selected by the host;
    /// the address alone is not evidence of authorization or account ownership.</summary>
    public sealed record SocialEndpoint(SocialChannel Channel, string Id)
    {
        public override string ToString() => nameof(SocialEndpoint);
    }

    /// <summary>Temporary media handle scoped to its originating capability instance.
    /// Do not persist, serialize as an address, or use as an identity.</summary>
    public abstract class SocialMediaReference { }

    public sealed record SocialMediaContent(string ContentType, ReadOnlyMemory<byte> Bytes)
    {
        public override string ToString() => nameof(SocialMediaContent);
    }

    public sealed record SocialPublication(SocialEndpoint Source, string Id, DateTimeOffset PublishedAt,
        string Text, string? Permalink, IReadOnlyList<SocialMediaReference> Media, bool UnsupportedMedia)
    {
        public override string ToString() => nameof(SocialPublication);
    }

    public sealed record SocialPublicationBatch(SocialEndpoint Source, IReadOnlyList<SocialPublication> Publications,
        bool HasMore, int UnverifiedTimes)
    {
        public override string ToString() => nameof(SocialPublicationBatch);
    }

    public interface ISocialMediaReader
    {
        Task<SocialMediaContent> DownloadAsync(SocialMediaReference reference, CancellationToken cancellationToken = default);
    }

    /// <summary>Optional public feed capability. Each enumeration starts a fresh provider query;
    /// callers own pagination/time budgets, proof of source ID, and persistent deduplication.</summary>
    public interface ISocialFeedReader : ISocialCapability, ISocialMediaReader
    {
        IAsyncEnumerable<SocialPublicationBatch> DiscoverAndReadAsync(string reference, CancellationToken cancellationToken = default);
        IAsyncEnumerable<SocialPublicationBatch> ReadKnownAsync(SocialEndpoint source, CancellationToken cancellationToken = default);
    }

    /// <summary>Optional host ingress adapter for native callback bytes (not application flow input).
    /// Validates the event against the expected source and maps it to a neutral publication.
    /// Null means no supported inbound publication; no claim of complete upstream history.</summary>
    public interface ISocialInboundReader : ISocialCapability, ISocialMediaReader
    {
        SocialPublication? ReadEvent(ReadOnlyMemory<byte> envelope, SocialEndpoint expectedSource);
    }

    /// <summary>Acceptance by the selected provider/runtime, not delivery or membership confirmation.
    /// The digest is a scoped correlation handle, not permission to retry or inspect a different account.</summary>
    public sealed record SocialSendReceipt(string ProviderIdentitySha256)
    {
        public override string ToString() => nameof(SocialSendReceipt);
    }

    public interface ISocialSender : ISocialCapability
    {
        Task<SocialSendReceipt> SendTextAsync(SocialEndpoint destination, string text, CancellationToken cancellationToken = default);
        Task<SocialSendReceipt> SendImageAsync(SocialEndpoint destination, SocialMediaContent image, string caption,
            CancellationToken cancellationToken = default);
    }

    public enum SocialFailure { Access, Response, Pagination, Media, SendUnconfirmed }

    public sealed class SocialException(SocialFailure reason) : Exception($"Social operation failed ({reason}).")
    {
        public SocialFailure Reason { get; } = reason;
    }
}
