using System.Text.Json;
using System.Text.RegularExpressions;

namespace Niobium.Facebook.ScrapeCreators
{
    internal static partial class PageResponse
    {
        [GeneratedRegex(@"\A[0-9]{1,32}\z")]
        private static partial Regex Numeric();

        [GeneratedRegex(@"\Ahttps://www\.facebook\.com/[a-zA-Z0-9._-]{1,128}/?\z")]
        private static partial Regex PageUrl();

        internal static bool IsPageId(string? page) => page is not null && Numeric().IsMatch(page);

        internal static bool ExplicitlyNonPublic(JsonElement response)
            => response.Field("isPrivate").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False);

        public static string ConfiguredUrl(string page)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(page);
            string url = Numeric().IsMatch(page) ? $"https://www.facebook.com/{page}/" : page;
            if (!PageUrl().IsMatch(url) || new Uri(url).AbsolutePath == "/")
            {
                throw new ArgumentException("Expected a numeric Page ID or canonical public Page URL.", nameof(page));
            }

            return url;
        }

        public static string Resolve(JsonElement profile, string configured, string url)
        {
            string id = profile.Text("id") ?? "";
            string canonical = profile.Text("url") ?? "";
            bool matches = Numeric().IsMatch(configured)
                ? id == configured
                : canonical.TrimEnd('/').Equals(url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
            // Profile business status is not visibility. The public-profile endpoint
            // can succeed for a public Page whose business flag is false.
            if (!matches || !Numeric().IsMatch(id) || !PageUrl().IsMatch(canonical)
                || profile.Field("success").ValueKind != JsonValueKind.True
                || profile.Field("isPrivate").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False))
            {
                throw new FacebookReadException(FacebookReadFailure.Access);
            }

            return id;
        }

        public static (FacebookPostBatch Batch, string? Cursor) Read(JsonElement response, string pageId)
        {
            JsonElement posts = response.Field("posts");
            if (response.Field("success").ValueKind != JsonValueKind.True || posts.ValueKind != JsonValueKind.Array)
            {
                throw new FacebookReadException(FacebookReadFailure.Response);
            }

            JsonElement next = response.Field("cursor");
            string? cursor = response.Text("cursor");
            if (next.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                && (string.IsNullOrWhiteSpace(cursor) || cursor.Length > 8192))
            {
                throw new FacebookReadException(FacebookReadFailure.Pagination);
            }

            int unverified = 0;
            List<FacebookPublication> results = [];
            foreach (JsonElement post in posts.EnumerateArray())
            {
                if (post.Field("author").Text("id") != pageId
                    || post.Field("isPublished").ValueKind is not (JsonValueKind.True or JsonValueKind.Undefined)
                    || post.Field("isDraft").ValueKind is not (JsonValueKind.False or JsonValueKind.Undefined))
                {
                    continue;
                }

                string? id = post.Text("id");
                string? link = post.Text("url");
                if (string.IsNullOrWhiteSpace(id) || !PublicLink(link)
                    || post.Field("text").ValueKind is not (JsonValueKind.String or JsonValueKind.Null or JsonValueKind.Undefined))
                {
                    throw new FacebookReadException(FacebookReadFailure.Response);
                }

                // publishTime can describe a shared original or its media.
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

                if (published > DateTimeOffset.UtcNow)
                {
                    continue;
                }

                (IReadOnlyList<FacebookPhoto> photos, bool unsupported) = Attachments(post);
                results.Add(new FacebookPublication(id, published,
                    link!, post.Text("text") ?? "", photos, unsupported));
            }

            return (new FacebookPostBatch(pageId, results.AsReadOnly(), cursor != null, unverified), cursor);
        }

        private static bool PublicLink(string? link) =>
            Uri.TryCreate(link, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps
            && uri.IdnHost == "www.facebook.com" && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && uri.Fragment.Length == 0 && (uri.Query.Length == 0 || PublicationQuery().IsMatch(uri.PathAndQuery));

        // Query identifiers are part of these public links. Only complete, unambiguous
        // sets of literal IDs are accepted, in either order for the two-key forms.
        [GeneratedRegex(@"\A/(?:(?:permalink|story)\.php\?(?:story_fbid=[a-zA-Z0-9]+&id=[0-9]+|id=[0-9]+&story_fbid=[a-zA-Z0-9]+)|photo(?:\.php|/?)\?fbid=[0-9]+)\z")]
        private static partial Regex PublicationQuery();

        private static (IReadOnlyList<FacebookPhoto>, bool) Attachments(JsonElement post)
        {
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
                if (IsPreview(url, video.Text("thumbnailUrl")) || IsPreview(url, link.Text("image_url")))
                {
                    return;
                }

                if (url is null || url.Length > 8192 || url.Any(char.IsWhiteSpace)
                    || !Uri.TryCreate(url, UriKind.Absolute, out Uri? address)
                    || address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort
                    || !address.IdnHost.EndsWith(".fbcdn.net", StringComparison.Ordinal)
                    || address.UserInfo.Length != 0 || address.Fragment.Length != 0 || address.AbsolutePath == "/")
                {
                    throw new FacebookReadException(FacebookReadFailure.Media);
                }

                bool original = unique.Add(url);
                if (original)
                {
                    photos.Add(new FacebookPhoto(address));
                }
            }
        }

        private static bool IsPreview(string? url, string? preview) =>
            Uri.TryCreate(preview, UriKind.Absolute, out Uri? thumbnail)
            && Uri.TryCreate(url, UriKind.Absolute, out Uri? photo)
            && thumbnail.GetLeftPart(UriPartial.Path) == photo.GetLeftPart(UriPartial.Path);

        private static JsonElement Field(this JsonElement obj, string name) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out JsonElement field) ? field : default;

        private static string? Text(this JsonElement obj, string name)
        {
            JsonElement field = obj.Field(name);
            return field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        }
    }
}
