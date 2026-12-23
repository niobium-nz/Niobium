namespace Niobium.Facebook
{
    public interface IFacebookPageReader
    {
        // Every enumeration resolves the configured Page afresh. Stop enumerating
        // when the caller's time window or read budget has been reached.
        IAsyncEnumerable<FacebookPostBatch> ReadAsync(string page, CancellationToken cancellationToken = default);

        // Use a previously verified numeric Page ID; a retry never falls back to
        // resolving a URL. Implementations without this capability must fail closed.
        IAsyncEnumerable<FacebookPostBatch> ReadByIdAsync(string pageId, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("This reader does not support preverified Page IDs.");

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
