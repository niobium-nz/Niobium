using System.Text.Json;
using System.Text.RegularExpressions;

namespace Niobium.SNS.Facebook
{
    internal static partial class PageJson
    {
        [GeneratedRegex(@"\A[0-9]{1,32}\z")]
        private static partial Regex Numeric();

        [GeneratedRegex(@"\Ahttps://www\.facebook\.com/[a-zA-Z0-9._-]{1,128}/?\z")]
        private static partial Regex PageUrl();

        internal static bool IsPageId(string? page) => page is not null && Numeric().IsMatch(page);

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

        internal static void RequirePublic(JsonElement response)
        {
            if (response.Field("isPrivate").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False)
                || response.Text("code") == "not_public")
            {
                throw new FacebookReadException(FacebookReadFailure.Access);
            }
        }

        internal static string Resolve(JsonElement profile, string configured, string url, bool acceptProfileQuery = false)
        {
            RequirePublic(profile);
            string id = profile.Text("id") ?? "";
            string canonical = profile.Text("url") ?? "";
            bool matches = IsPageId(configured)
                ? id == configured
                : canonical.TrimEnd('/').Equals(url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
            bool canonicalPublic = PageUrl().IsMatch(canonical)
                || (acceptProfileQuery && canonical == "https://www.facebook.com/profile.php?id=" + id);
            if (!matches || !IsPageId(id) || !canonicalPublic
                || profile.Field("success").ValueKind != JsonValueKind.True)
            {
                throw new FacebookReadException(FacebookReadFailure.Access);
            }

            return id;
        }

        internal static bool IsPagePost(JsonElement post, string pageId) =>
            post.Field("author").Text("id") == pageId
            && post.Field("isPublished").ValueKind is (JsonValueKind.True or JsonValueKind.Undefined)
            && post.Field("isDraft").ValueKind is (JsonValueKind.False or JsonValueKind.Undefined)
            && post.Field("isPrivate").ValueKind is (JsonValueKind.False or JsonValueKind.Undefined);

        internal static JsonElement Posts(JsonElement response)
        {
            JsonElement posts = response.Field("posts");
            if (response.Field("success").ValueKind != JsonValueKind.True || posts.ValueKind != JsonValueKind.Array)
            {
                throw new FacebookReadException(FacebookReadFailure.Response);
            }

            return posts;
        }

        internal static string? Cursor(JsonElement response)
        {
            _ = Posts(response);
            JsonElement field = response.Field("cursor");
            string? cursor = response.Text("cursor");
            if (field.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                && (string.IsNullOrWhiteSpace(cursor) || cursor.Length > 8192))
            {
                throw new FacebookReadException(FacebookReadFailure.Pagination);
            }

            return cursor;
        }

        internal static (string Id, string Link, string Caption) Identity(JsonElement post, string idField, bool requireNumeric = true)
        {
            string? id = post.Text(idField);
            string? link = post.Text("url");
            bool valid = requireNumeric ? IsPageId(id) : !string.IsNullOrWhiteSpace(id);
            if (!valid || !PublicLink(link)
                || post.Field("text").ValueKind is not (JsonValueKind.String or JsonValueKind.Null or JsonValueKind.Undefined))
            {
                throw new FacebookReadException(FacebookReadFailure.Response);
            }

            return (id!, link!, post.Text("text") ?? "");
        }

        internal static void AddPhoto(List<FacebookPhoto> photos, HashSet<string> unique, string? url)
        {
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

        internal static bool IsConcretePhoto(string? id, string? url) =>
            IsPageId(id) && PublicLink(url) && Uri.TryCreate(url, UriKind.Absolute, out Uri? photo)
            && photo.AbsolutePath is ("/photo" or "/photo/" or "/photo.php") && photo.Query == "?fbid=" + id;

        private static bool PublicLink(string? link) =>
            Uri.TryCreate(link, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps
            && uri.IdnHost == "www.facebook.com" && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && uri.Fragment.Length == 0 && (uri.Query.Length == 0 || PublicationQuery().IsMatch(uri.PathAndQuery));

        // Query identifiers are part of these public links. Only complete, unambiguous
        // sets of literal IDs are accepted, in either order for the two-key forms.
        [GeneratedRegex(@"\A/(?:(?:permalink|story)\.php\?(?:story_fbid=[a-zA-Z0-9]+&id=[0-9]+|id=[0-9]+&story_fbid=[a-zA-Z0-9]+)|photo(?:\.php|/?)\?fbid=[0-9]+)\z")]
        private static partial Regex PublicationQuery();

        internal static bool IsPreview(string? url, string? preview) =>
            Uri.TryCreate(preview, UriKind.Absolute, out Uri? thumbnail)
            && Uri.TryCreate(url, UriKind.Absolute, out Uri? photo)
            && thumbnail.GetLeftPart(UriPartial.Path) == photo.GetLeftPart(UriPartial.Path);

        internal static JsonElement Field(this JsonElement obj, string name) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out JsonElement field) ? field : default;

        internal static string? Text(this JsonElement obj, string name)
        {
            JsonElement field = obj.Field(name);
            return field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        }
    }
}
