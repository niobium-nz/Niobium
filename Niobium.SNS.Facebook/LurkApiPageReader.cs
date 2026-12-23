using System.Text.Json;

namespace Niobium.SNS.Facebook
{
    internal sealed class LurkApiPageReader(HttpClient client, string key, TimeProvider clock)
        : PageReader(client, key, "https://api.lurkapi.com/v1/facebook/profile", clock)
    {
        protected override string ProfileUrl(string page) => PageJson.IsPageId(page)
            ? "https://www.facebook.com/profile.php?id=" + page
            : base.ProfileUrl(page);

        protected override string Resolve(JsonElement response, string configured, string url)
        {
            if (response.Text("type") != "page")
            {
                throw new FacebookReadException(FacebookReadFailure.Access);
            }

            // The timeline is keyed by the profile id. The separate page_id field is for Ad Library.
            return PageJson.Resolve(response, configured, url, acceptProfileQuery: true);
        }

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

                JsonElement timestamp = post.Field("created_at");
                if (timestamp.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                {
                    unverified++;
                    continue;
                }

                if (timestamp.ValueKind != JsonValueKind.Number || !timestamp.TryGetInt64(out long seconds)
                    || seconds <= 0 || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                {
                    throw new FacebookReadException(FacebookReadFailure.Response);
                }

                // Never use the embedded shared post's time, caption, author or media.
                DateTimeOffset published = DateTimeOffset.FromUnixTimeSeconds(seconds);
                if (published > now)
                {
                    continue;
                }

                (string id, string link, string caption) = PageJson.Identity(post, "post_id");
                (IReadOnlyList<FacebookPhoto> photos, bool unsupported) = Attachments(post);
                results.Add(new FacebookPublication(id, published, link, caption, photos, unsupported));
            }

            return new FacebookPostBatch(pageId, results.AsReadOnly(), hasMore, unverified);
        }

        private static (IReadOnlyList<FacebookPhoto>, bool) Attachments(JsonElement post)
        {
            JsonElement shared = post.Field("shared_post");
            JsonElement link = post.Field("link");
            if (shared.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                // The flattened media list does not label ownership for shares.
                return (Array.Empty<FacebookPhoto>(), true);
            }

            bool unsupported = link.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
            JsonElement media = post.Field("media");
            if (media.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                return (Array.Empty<FacebookPhoto>(), unsupported);
            }

            if (media.ValueKind != JsonValueKind.Array)
            {
                throw new FacebookReadException(FacebookReadFailure.Media);
            }

            bool mixed = unsupported || media.EnumerateArray().Any(item => item.Text("type") != "image");
            var previews = media.EnumerateArray().Where(item => item.Text("type") != "image")
                .Select(item => item.Text("image_url")).Append(link.Text("image_url")).ToArray();
            List<FacebookPhoto> photos = [];
            HashSet<string> unique = new(StringComparer.Ordinal);
            foreach (JsonElement item in media.EnumerateArray())
            {
                if (item.Text("type") != "image")
                {
                    unsupported = true;
                    continue;
                }

                string? url = item.Text("image_url");
                if (previews.Any(preview => PageJson.IsPreview(url, preview))
                    || (mixed && !PageJson.IsConcretePhoto(item.Text("id"), item.Text("url"))))
                {
                    // A link/video preview may be missing or use a different CDN path.
                    // Keep mixed-post images only with their own Facebook photo identity.
                    unsupported = true;
                    continue;
                }

                PageJson.AddPhoto(photos, unique, url);
            }

            return (photos.AsReadOnly(), unsupported);
        }
    }
}
