using System.Text.Json;

namespace Niobium.SNS.Facebook
{
    internal sealed class ScrapeCreatorsPageReader(HttpClient client, string key, TimeProvider clock)
        : PageReader(client, key, "https://api.scrapecreators.com/v1/facebook/profile", clock)
    {
        protected override string Resolve(JsonElement response, string configured, string url)
            => PageJson.Resolve(response, configured, url);

        protected override FacebookPostBatch Read(JsonElement response, string pageId, bool hasMore, DateTimeOffset now)
        {
            int unverified = 0;
            List<FacebookPublication> results = [];
            foreach (JsonElement post in PageJson.Posts(response).EnumerateArray())
            {
                if (!PageJson.IsPagePost(post, pageId))
                {
                    continue;
                }

                // publishTime may describe a shared original or its media.
                (string id, string link, string caption) = PageJson.Identity(post, "id", requireNumeric: false);
                JsonElement timestamp = post.Field("parent_publication_time");
                if (timestamp.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                {
                    unverified++;
                    continue;
                }

                string? iso = post.Text("parent_publication_time");
                if (iso == null || !(iso.EndsWith('Z') || iso.EndsWith("+00:00", StringComparison.Ordinal))
                    || !timestamp.TryGetDateTimeOffset(out DateTimeOffset published) || published <= DateTimeOffset.UnixEpoch)
                {
                    throw new FacebookReadException(FacebookReadFailure.Response);
                }

                if (published > now)
                {
                    continue;
                }

                (IReadOnlyList<FacebookPhoto> photos, bool unsupported) = Attachments(post);
                results.Add(new FacebookPublication(id, published, link, caption, photos, unsupported));
            }

            return new FacebookPostBatch(pageId, results.AsReadOnly(), hasMore, unverified);
        }

        private static (IReadOnlyList<FacebookPhoto>, bool) Attachments(JsonElement post)
        {
            if (post.Field("shared_post").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                || post.Field("shared_post_id").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                return (Array.Empty<FacebookPhoto>(), true);
            }

            JsonElement video = post.Field("videoDetails");
            bool mixed = video.ValueKind switch
            {
                JsonValueKind.Undefined or JsonValueKind.Null => false,
                JsonValueKind.Object => video.EnumerateObject().Any(p => p.Value.ValueKind is not
                    (JsonValueKind.Null or JsonValueKind.False) && p.Value.ToString().Length != 0),
                _ => true
            };
            JsonElement link = post.Field("link_attachment");
            bool linked = link.ValueKind switch
            {
                JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.False => false,
                JsonValueKind.Object => link.EnumerateObject().Any(),
                _ => true
            };
            // Only the explicit album can supply originals on a mixed post.
            // The scalar image field can be a preview or a video thumbnail.
            bool unsupported = mixed || linked;
            List<FacebookPhoto> photos = [];
            HashSet<string> unique = new(StringComparer.Ordinal);
            JsonElement images = post.Field("images");
            if (images.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement image in images.EnumerateArray())
                {
                    Add(image);
                }
            }
            else if (images.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                throw new FacebookReadException(FacebookReadFailure.Media);
            }

            JsonElement single = post.Field("image");
            if (!unsupported && photos.Count == 0 && single.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                Add(single);
            }

            return (photos.AsReadOnly(), unsupported);

            void Add(JsonElement image)
            {
                string? url = image.ValueKind == JsonValueKind.String ? image.GetString() : null;
                if (PageJson.IsPreview(url, video.Text("thumbnailUrl")) || PageJson.IsPreview(url, link.Text("image_url")))
                {
                    return;
                }

                PageJson.AddPhoto(photos, unique, url);
            }
        }
    }
}
