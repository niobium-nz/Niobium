namespace Niobium.SNS.Facebook
{
    public interface IFacebookPageReader
    {
        // Discover/verify a public Page and enumerate its timeline. Prefer ReadByIdAsync
        // for routine polling. Every enumeration starts without a provider cursor.
        IAsyncEnumerable<FacebookPostBatch> ReadAsync(string page, CancellationToken cancellationToken = default);

        // Use a preverified numeric Page ID. The caller bounds time and batches; stop
        // enumerating without making more requests. Cursors belong to the enumeration.
        IAsyncEnumerable<FacebookPostBatch> ReadByIdAsync(string pageId, CancellationToken cancellationToken = default);

        Task<FacebookImage> DownloadAsync(FacebookPhoto photo, CancellationToken cancellationToken = default);
    }

    public sealed class FacebookPostBatch(string pageId, IReadOnlyList<FacebookPublication> posts, bool hasMore,
        int unverifiedTimes = 0)
    {
        public string PageId { get; } = pageId;
        public IReadOnlyList<FacebookPublication> Posts { get; } = posts;
        public bool HasMore { get; } = hasMore;
        public int UnverifiedTimes { get; } = unverifiedTimes;
    }

    public sealed class FacebookPublication(string id, DateTimeOffset publishedAt, string permalink, string text,
        IReadOnlyList<FacebookPhoto> photos, bool unsupportedMedia)
    {
        // Facebook's own outer publication ID, not a URL, media ID or provider cursor.
        // A consumer stores PageId + Id to deduplicate. When replacing a backend,
        // verify ID agreement; existing ScrapeCreators feeds may contain opaque IDs.
        public string Id { get; } = id;
        public DateTimeOffset PublishedAt { get; } = publishedAt;
        public string Permalink { get; } = permalink;
        public string Text { get; } = text;
        public IReadOnlyList<FacebookPhoto> Photos { get; } = photos;
        public bool UnsupportedMedia { get; } = unsupportedMedia;
    }

    // A temporary CDN address is never a model ID, public property or log message.
    public sealed class FacebookPhoto
    {
        internal FacebookPhoto(Uri address) => Address = address;
        internal Uri Address { get; }
    }

    public sealed class FacebookImage(string contentType, ReadOnlyMemory<byte> bytes)
    {
        public string ContentType { get; } = contentType;
        public ReadOnlyMemory<byte> Bytes { get; } = bytes;
    }

    public enum FacebookReadFailure
    {
        Access,
        Response,
        Pagination,
        Media
    }

    public sealed class FacebookReadException(FacebookReadFailure reason)
        : Exception($"Facebook Page read failed ({reason}).")
    {
        public FacebookReadFailure Reason { get; } = reason;
    }
}
