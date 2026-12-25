using System.Runtime.CompilerServices;

namespace Niobium.SNS.Facebook
{
    internal sealed class FacebookSocialFeed(IFacebookPageReader reader) : ISocialFeedReader
    {
        private readonly object binding = new();
        private sealed class MediaReference(object owner, FacebookPhoto photo) : SocialMediaReference
        {
            internal object Owner { get; } = owner;
            internal FacebookPhoto Photo { get; } = photo;
        }

        public SocialChannel Channel => SocialChannel.Facebook;
        public SocialFeatures Features => SocialFeatures.PublicFeed | SocialFeatures.MediaDownload;

        public IAsyncEnumerable<SocialPublicationBatch> DiscoverAndReadAsync(string reference, CancellationToken cancellationToken = default)
            => Map(reader.ReadAsync(reference, cancellationToken), cancellationToken);

        public IAsyncEnumerable<SocialPublicationBatch> ReadKnownAsync(SocialEndpoint source, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(source);
            if (source.Channel != Channel)
                throw new ArgumentException("Unexpected social channel.", nameof(source));
            return Map(reader.ReadByIdAsync(source.Id, cancellationToken), cancellationToken);
        }

        private async IAsyncEnumerable<SocialPublicationBatch> Map(IAsyncEnumerable<FacebookPostBatch> stream,
            [EnumeratorCancellation] CancellationToken token)
        {
            await using var batches = stream.GetAsyncEnumerator(token);
            while (true)
            {
                FacebookPostBatch current;
                try
                {
                    if (!await batches.MoveNextAsync())
                        break;
                    current = batches.Current;
                }
                catch (FacebookReadException error)
                {
                    throw Translate(error);
                }

                SocialEndpoint source = new(Channel, current.PageId);
                yield return new(source, current.Posts.Select(post => new SocialPublication(source, post.Id,
                    post.PublishedAt, post.Text, post.Permalink, post.Photos.Select(photo =>
                        (SocialMediaReference)new MediaReference(binding, photo)).ToArray(), post.UnsupportedMedia)).ToArray(),
                    current.HasMore, current.UnverifiedTimes);
            }
        }

        public async Task<SocialMediaContent> DownloadAsync(SocialMediaReference reference, CancellationToken cancellationToken = default)
        {
            if (reference is not MediaReference media || media.Owner != binding)
                throw new ArgumentException("Expected a media handle from this feed.", nameof(reference));
            try
            {
                var image = await reader.DownloadAsync(media.Photo, cancellationToken);
                return new(image.ContentType, image.Bytes);
            }
            catch (FacebookReadException error) { throw Translate(error); }
        }

        private static SocialException Translate(FacebookReadException error) => new(error.Reason switch
        {
            FacebookReadFailure.Access => SocialFailure.Access,
            FacebookReadFailure.Pagination => SocialFailure.Pagination,
            FacebookReadFailure.Media => SocialFailure.Media,
            _ => SocialFailure.Response
        });
    }
}
