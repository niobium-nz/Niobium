using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Niobium.SNS.Facebook
{
    internal abstract class PageReader(HttpClient client, string apiKey, string profile, TimeProvider clock) : IFacebookPageReader
    {
        protected virtual string ProfileUrl(string page) => PageJson.ConfiguredUrl(page);

        protected abstract string Resolve(JsonElement response, string configured, string url);

        protected abstract FacebookPostBatch Read(JsonElement response, string pageId, bool hasMore, DateTimeOffset now);
        private const int Limit = 8 * 1024 * 1024;

        public async IAsyncEnumerable<FacebookPostBatch> ReadAsync(string page,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            string url = ProfileUrl(page);
            JsonElement result = await ReadJsonAsync("?url=" + Uri.EscapeDataString(url), cancellationToken);
            string id = Resolve(result, page, url);
            await foreach (FacebookPostBatch batch in ReadPostsAsync(id, cancellationToken))
            {
                yield return batch;
            }
        }

        public IAsyncEnumerable<FacebookPostBatch> ReadByIdAsync(string pageId, CancellationToken cancellationToken = default)
        {
            if (!PageJson.IsPageId(pageId))
            {
                throw new ArgumentException("Expected a previously verified numeric Page ID.", nameof(pageId));
            }

            return ReadPostsAsync(pageId, cancellationToken);
        }

        private async IAsyncEnumerable<FacebookPostBatch> ReadPostsAsync(string id,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            HashSet<string> seen = new(StringComparer.Ordinal);
            string? cursor = null;
            do
            {
                string path = "/posts?pageId=" + id;
                if (cursor != null)
                {
                    path += "&cursor=" + Uri.EscapeDataString(cursor);
                }

                JsonElement response = await ReadJsonAsync(path, cancellationToken);
                PageJson.RequirePublic(response);
                cursor = PageJson.Cursor(response);
                if (cursor != null)
                {
                    bool advanced = seen.Add(cursor);
                    if (!advanced)
                    {
                        throw new FacebookReadException(FacebookReadFailure.Pagination);
                    }
                }

                yield return Read(response, id, cursor is not null, clock.GetUtcNow());
            }
            while (cursor != null);
        }

        public async Task<FacebookImage> DownloadAsync(FacebookPhoto photo, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(photo);
            using HttpRequestMessage request = new(HttpMethod.Get, photo.Address);
            (string? type, byte[] bytes) = await ReadResponseAsync(request, FacebookReadFailure.Media, cancellationToken);
            bool supported = type switch
            {
                "image/jpeg" => bytes.Length > 3 && bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[255, 216, 255]),
                "image/png" => bytes.Length > 8 && bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]),
                _ => false
            };
            if (!supported)
            {
                throw new FacebookReadException(FacebookReadFailure.Media);
            }

            return new FacebookImage(type!, bytes);
        }

        private async Task<JsonElement> ReadJsonAsync(string suffix, CancellationToken token)
        {
            // Only a fixed API endpoint receives the key. Never set it on the client defaults.
            using HttpRequestMessage request = new(HttpMethod.Get, profile + suffix);
            request.Headers.Add("x-api-key", apiKey);
            (_, byte[] bytes) = await ReadResponseAsync(request, FacebookReadFailure.Access, token);
            try
            {
                using JsonDocument response = JsonDocument.Parse(bytes);
                return response.RootElement.Clone();
            }
            catch (JsonException)
            {
                throw new FacebookReadException(FacebookReadFailure.Response);
            }
        }

        private async Task<(string? Type, byte[] Bytes)> ReadResponseAsync(HttpRequestMessage request,
            FacebookReadFailure failure, CancellationToken token)
        {
            using CancellationTokenSource bound = CancellationTokenSource.CreateLinkedTokenSource(token);
            bound.CancelAfter(client.Timeout);
            try
            {
                using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, bound.Token);
                if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > Limit)
                {
                    throw new FacebookReadException(failure);
                }

                await response.Content.LoadIntoBufferAsync(Limit, bound.Token);
                byte[] bytes = await response.Content.ReadAsByteArrayAsync(bound.Token);
                return (response.Content.Headers.ContentType?.MediaType, bytes);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw new OperationCanceledException(token);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
            {
                throw new FacebookReadException(failure);
            }
        }
    }
}
