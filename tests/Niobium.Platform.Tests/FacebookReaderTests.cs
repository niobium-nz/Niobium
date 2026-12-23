using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Niobium.Facebook;
using Niobium.Facebook.ScrapeCreators;

namespace Niobium.Platform.Tests
{
    [TestClass]
    public sealed class FacebookReaderTests
    {
        private const string Page = "https://www.facebook.com/Example/";
        private const string First = "https://photos.fbcdn.net/a?temporary=first";
        private const string Second = "https://photos.fbcdn.net/b?temporary=second";
        private const string Key = "synthetic-test";
        private static readonly string Client = typeof(IFacebookPageReader).FullName!;
        private static readonly object Profile = new { success = true, id = "125", isBusinessPageActive = true, url = Page };

        private static object Post(string author = "125", string[]? images = null) =>
            new { author = new { id = author }, id = "opaque", publishTime = 1, parent_publication_time = "2025-04-07T12:34:56.123Z", text = "Caption\\n🌿", url = Page + "posts/1", images };

        private sealed class Responses(params HttpResponseMessage[] responses) : DelegatingHandler
        {
            public List<Uri> Requests { get; } = [];

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Uri address = request.RequestUri!;
                Assert.AreEqual(HttpMethod.Get, request.Method);
                Assert.AreEqual("https", address.Scheme);
                if (address.Host == "api.scrapecreators.com")
                {
                    Assert.AreEqual(Key, request.Headers.GetValues("x-api-key").Single());
                }
                else
                {
                    Assert.AreEqual("photos.fbcdn.net", address.Host);
                    Assert.IsFalse(request.Headers.Contains("x-api-key"));
                }

                Assert.IsFalse(request.Headers.Contains("Cookie"));
                Requests.Add(address);
                return Task.FromResult(responses[Requests.Count - 1]);
            }
        }

        private static ServiceProvider Host(Responses responses)
        {
            ServiceCollection services = new();
            services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
            services.AddScrapeCreatorsFacebook(Key);
            services.AddHttpClient(Client).AddHttpMessageHandler(() => responses);
            return services.BuildServiceProvider();
        }

        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

        private static HttpResponseMessage Photo(string mime, byte[] data)
        {
            ByteArrayContent content = new(data);
            content.Headers.ContentType = new(mime);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        [TestMethod]
        public async Task OnlyPageAuthorsPassAndKeysStayOffOrderedPhotoDownloads()
        {
            Responses responses = new(Json(Profile),
                Json(new { success = true, cursor = "a+&?#", posts = new object[] {
                    Post("666", ["https://invalid.example"]), new { id = "125_1" },
                    new { author = new { id = "125" }, isPublished = false },
                    new { author = new { id = "125" }, isDraft = true },
                    new { author = new { id = "125" }, parent_publication_time = "9999-01-01T00:00:00Z", id = "future", url = Page },
                    Post(images: [First, Second, First]) } }),
                Photo("image/jpeg", [255, 216, 255, 5]), Photo("image/png", [137, 80, 78, 71, 13, 10, 26, 10, 4]),
                Json(new { success = true, posts = new[] { Post() } }));
            await using ServiceProvider host = Host(responses);
            IFacebookPageReader reader = host.GetRequiredService<IFacebookPageReader>();
            await using IAsyncEnumerator<FacebookPostBatch> stream = reader.ReadAsync(Page).GetAsyncEnumerator();
            Assert.IsTrue(await stream.MoveNextAsync());
            Assert.AreEqual("125", stream.Current.PageId);
            Assert.IsTrue(stream.Current.HasMore);
            FacebookPublication post = stream.Current.Posts.Single();
            Assert.AreEqual("Caption\\n🌿", post.Text);
            Assert.AreEqual(DateTimeOffset.Parse("2025-04-07T12:34:56.123Z"), post.PublishedAt);
            Assert.AreEqual("opaque", post.Id);
            Assert.AreEqual(Page + "posts/1", post.Permalink);
            Assert.IsFalse(post.UnsupportedMedia);
            Assert.HasCount(2, post.Photos);
            Assert.DoesNotContain("temporary", JsonSerializer.Serialize(post));
            Assert.AreEqual("image/jpeg", (await reader.DownloadAsync(post.Photos[0])).ContentType);
            Assert.AreEqual(9, (await reader.DownloadAsync(post.Photos[1])).Bytes.Length);
            Assert.IsTrue(await stream.MoveNextAsync());
            Assert.IsFalse(stream.Current.HasMore);
            Assert.IsFalse(await stream.MoveNextAsync());
            Assert.HasCount(5, responses.Requests);
            Assert.AreEqual("/v1/facebook/profile?url=" + Uri.EscapeDataString(Page), responses.Requests[0].PathAndQuery);
            Assert.AreEqual("/v1/facebook/profile/posts?pageId=125", responses.Requests[1].PathAndQuery);
            Assert.AreEqual(First, responses.Requests[2].AbsoluteUri);
            Assert.AreEqual(Second, responses.Requests[3].AbsoluteUri);
            Assert.AreEqual("?pageId=125&cursor=a%2B%26%3F%23", responses.Requests[4].Query);
        }

        [TestMethod]
        public async Task PinnedIdReadsOnlyPostsAndStillFiltersAuthorsAndDates()
        {
            Responses responses = new(
                Json(new { success = true, cursor = "a+&", posts = new object[]
                {
                    Post("666", ["https://invalid.example"]),
                    new { id = "missing-author" },
                    new { author = new { id = "125" }, id = "missing-time", url = Page },
                    new { author = new { id = "125" }, isDraft = true },
                    Post()
                } }),
                Json(new { success = true, posts = Array.Empty<object>() }));
            await using ServiceProvider host = Host(responses);
            var reader = host.GetRequiredService<IFacebookPageReader>();
            var batches = await reader.ReadByIdAsync("125").ToListAsync();
            Assert.HasCount(2, batches);
            Assert.AreEqual("125", batches[0].PageId);
            Assert.AreEqual("opaque", batches[0].Posts.Single().Id);
            Assert.AreEqual(1, batches[0].UnverifiedTimes);
            Assert.IsTrue(batches[0].HasMore);
            Assert.IsFalse(batches[1].HasMore);
            Assert.IsEmpty(batches[1].Posts);
            CollectionAssert.AreEqual(new[]
            {
                "/v1/facebook/profile/posts?pageId=125",
                "/v1/facebook/profile/posts?pageId=125&cursor=a%2B%26"
            }, responses.Requests.Select(uri => uri.PathAndQuery).ToArray());
        }

        [TestMethod]
        [DataRow("")]
        [DataRow("https://www.facebook.com/Example/")]
        [DataRow("125&cursor=other")]
        [DataRow("１２５")]
        public void PinnedIdAcceptsOnlyASingleNumericPage(string value)
        {
            using Responses responses = new();
            using ServiceProvider host = Host(responses);
            var reader = host.GetRequiredService<IFacebookPageReader>();
            Assert.Throws<ArgumentException>(() => { _ = reader.ReadByIdAsync(value); });
            Assert.IsEmpty(responses.Requests);
        }

        [TestMethod]
        [DataRow(403)]
        [DataRow(404)]
        public async Task UnavailablePinnedPageIsNotAnEmptyFeed(int status)
        {
            Responses responses = new(new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = JsonContent.Create(new { success = false, posts = Array.Empty<object>() })
            });
            await using ServiceProvider host = Host(responses);
            var reader = host.GetRequiredService<IFacebookPageReader>();
            var error = await Assert.ThrowsAsync<FacebookReadException>(async () => await reader.ReadByIdAsync("125").ToListAsync());
            Assert.AreEqual(FacebookReadFailure.Access, error.Reason);
            Assert.HasCount(1, responses.Requests);
        }

        [TestMethod]
        public async Task ExplicitlyPrivatePinnedPageDoesNotYieldPosts()
        {
            Responses responses = new(Json(new { success = true, isPrivate = true, posts = new[] { Post() } }));
            await using ServiceProvider host = Host(responses);
            var reader = host.GetRequiredService<IFacebookPageReader>();
            var error = await Assert.ThrowsAsync<FacebookReadException>(async () => await reader.ReadByIdAsync("125").ToListAsync());
            Assert.AreEqual(FacebookReadFailure.Access, error.Reason);
            Assert.HasCount(1, responses.Requests);
        }

        [TestMethod]
        public async Task OpaquePaginationStartsFreshAndDoesNotCycle()
        {
            object batch = new { success = true, cursor = "same", posts = Array.Empty<object>() };
            Responses responses = new(Json(Profile), Json(batch), Json(batch), Json(Profile), Json(batch));
            await using ServiceProvider host = Host(responses);
            IFacebookPageReader reader = host.GetRequiredService<IFacebookPageReader>();
            FacebookReadException ex = await Assert.ThrowsAsync<FacebookReadException>(async () => await reader.ReadAsync("125").ToListAsync());
            Assert.AreEqual(FacebookReadFailure.Pagination, ex.Reason);
            FacebookPostBatch first = await reader.ReadAsync("125").FirstAsync();
            Assert.AreEqual("125", first.PageId);
            Assert.AreEqual(responses.Requests[1], responses.Requests[4]);
        }

        [TestMethod]
        [DataRow("permalink.php?story_fbid=123&id=125", true)]
        [DataRow("story.php?id=125&story_fbid=pfbid123", true)]
        [DataRow("photo/?fbid=123", true)]
        [DataRow("photo.php?fbid=123", true)]
        [DataRow("permalink.php?story_fbid=123&id=125&access_token=secret", false)]
        [DataRow("permalink.php?id=125&id=123", false)]
        [DataRow("photo/?fbid=123&fbid=321", false)]
        [DataRow("photo/?fbid=123%26token%3Dsecret", false)]
        [DataRow("posts/123?token=secret", false)]
        public async Task PermalinksAcceptOnlyPublicationIdentifiers(string path, bool accepted)
        {
            string url = "https://www.facebook.com/" + path;
            var post = new { author = new { id = "125" }, id = "1", parent_publication_time = "2025-04-07T12:34:56Z", url };
            Responses responses = new(Json(Profile), Json(new { success = true, posts = new[] { post } }));
            await using ServiceProvider host = Host(responses);
            IFacebookPageReader reader = host.GetRequiredService<IFacebookPageReader>();
            if (accepted)
            {
                FacebookPostBatch batch = await reader.ReadAsync(Page).FirstAsync();
                Assert.AreEqual(url, batch.Posts.Single().Permalink);
            }
            else
            {
                await Assert.ThrowsAsync<FacebookReadException>(async () => await reader.ReadAsync(Page).FirstAsync());
            }
        }

        [TestMethod]
        public async Task MissingParentTimesAreReportedAndNeverInferredFromMedia()
        {
            var author = new { id = "125" };
            object[] posts = [
                new { author, id = "1", publishTime = 123, url = Page },
                new { author, id = "2", publishTime = 456, parent_publication_time = (string?)null, url = Page },
                Post()];
            Responses responses = new(Json(Profile), Json(new { success = true, posts }));
            await using ServiceProvider host = Host(responses);
            IFacebookPageReader reader = host.GetRequiredService<IFacebookPageReader>();
            FacebookPostBatch batch = await reader.ReadAsync(Page).FirstAsync();
            Assert.AreEqual(2, batch.UnverifiedTimes);
            Assert.AreEqual("opaque", batch.Posts.Single().Id);
        }

        [TestMethod]
        [DataRow("2025-04-07T00:00:00")]
        [DataRow("2025-04-07T00:00:00+12:00")]
        [DataRow("not-a-timestampZ")]
        public async Task InvalidParentTimesFailClosed(string value)
        {
            var post = new { author = new { id = "125" }, id = "1", parent_publication_time = value, url = Page };
            Responses responses = new(Json(Profile), Json(new { success = true, posts = new[] { post } }));
            await using ServiceProvider host = Host(responses);
            IFacebookPageReader reader = host.GetRequiredService<IFacebookPageReader>();
            await Assert.ThrowsAsync<FacebookReadException>(async () => await reader.ReadAsync(Page).FirstAsync());
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task PublicPageDoesNotRequireAnActiveBusinessProfile(bool explicitPublic)
        {
            object profile = explicitPublic
                ? new { success = true, id = "125", url = Page, isBusinessPageActive = false, isPrivate = false }
                : new { success = true, id = "125", url = Page, isBusinessPageActive = false };
            Responses responses = new(Json(profile), Json(new { success = true,
                posts = new[] { Post("666"), Post(images: [First]) } }));
            await using ServiceProvider host = Host(responses);
            var reader = host.GetRequiredService<IFacebookPageReader>();
            FacebookPostBatch batch = await reader.ReadAsync(explicitPublic ? "125" : Page).FirstAsync();
            Assert.AreEqual("125", batch.PageId);
            Assert.HasCount(1, batch.Posts);
            Assert.AreEqual("opaque", batch.Posts.Single().Id);
            Assert.HasCount(1, batch.Posts.Single().Photos);
            Assert.HasCount(2, responses.Requests);
        }

        [TestMethod]
        public async Task ProfileIdentityAndPublicAccessAreRequired()
        {
            foreach (object profile in new object[] {
                new { success = true, id = "125", url = Page, isPrivate = true, isBusinessPageActive = true },
                new { success = true, id = "125", url = Page, isPrivate = true, isBusinessPageActive = false },
                new { success = true, id = "125", url = Page, isPrivate = "false" },
                new { success = true, id = "125", url = Page, isPrivate = (bool?)null },
                new { success = true, id = "125", url = Page + "different", isBusinessPageActive = true },
                new { success = true, id = "bad", url = Page, isBusinessPageActive = true },
                new { success = false } })
            {
                Responses responses = new(Json(profile));
                await using ServiceProvider host = Host(responses);
                IFacebookPageReader reader = host.GetRequiredService<IFacebookPageReader>();
                await Assert.ThrowsAsync<FacebookReadException>(async () => await reader.ReadAsync(Page).FirstAsync());
                Assert.HasCount(1, responses.Requests);
            }
        }

        [TestMethod]
        public async Task UntrustedAddressesAndRedirectsFailWithoutForwardingTheKey()
        {
            Responses responses = new(Json(Profile), new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
            {
                Headers = { Location = new Uri("https://untrusted.example/") }
            });
            await using ServiceProvider host = Host(responses);
            IFacebookPageReader reader = host.GetRequiredService<IFacebookPageReader>();
            await Assert.ThrowsAsync<ArgumentException>(async () => await reader.ReadAsync(Page + "?id=not-a-page").FirstAsync());
            await Assert.ThrowsAsync<FacebookReadException>(async () => await reader.ReadAsync("126").FirstAsync());
            FacebookReadException ex = await Assert.ThrowsAsync<FacebookReadException>(async () => await reader.ReadAsync(Page).FirstAsync());
            Assert.AreEqual(FacebookReadFailure.Access, ex.Reason);
            Assert.DoesNotContain(Key, ex.ToString());
            Assert.HasCount(2, responses.Requests);
            HttpMessageHandler handler = host.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(Client);
            while (handler is DelegatingHandler outer)
            {
                handler = outer.InnerHandler!;
            }

            SocketsHttpHandler sockets = (SocketsHttpHandler)handler;
            Assert.IsFalse(sockets.AllowAutoRedirect);
            Assert.IsFalse(sockets.UseCookies);
        }

        [TestMethod]
        [DataRow("https://evilfbcdn.net/img")]
        [DataRow("https://photos.fbcdn.net.evil.example/img")]
        [DataRow("http://photos.fbcdn.net/img")]
        [DataRow("https://bad@photos.fbcdn.net/img")]
        [DataRow("https://photos.fbcdn.net:8080/img")]
        public async Task OneInvalidPhotoRejectsTheAlbum(string url)
        {
            Responses responses = new(Json(Profile), Json(new { success = true, posts = new[] { Post(images: [First, url]) } }));
            await using ServiceProvider host = Host(responses);
            IFacebookPageReader reader = host.GetRequiredService<IFacebookPageReader>();
            FacebookReadException ex = await Assert.ThrowsAsync<FacebookReadException>(async () => await reader.ReadAsync(Page).FirstAsync());
            Assert.AreEqual(FacebookReadFailure.Media, ex.Reason);
            Assert.DoesNotContain(url, ex.ToString());
            Assert.HasCount(2, responses.Requests);
        }

        [TestMethod]
        public async Task MissingPublicationAndOversizedOrMalformedResponsesFailClosed()
        {
            Responses responses = new(Json(Profile), Json(new { success = true, posts = new[] { new { author = new { id = "125" } } } }),
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("invalid") },
                Photo("application/json", new byte[8 * 1024 * 1024 + 1]), new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            await using ServiceProvider host = Host(responses);
            IFacebookPageReader reader = host.GetRequiredService<IFacebookPageReader>();
            foreach (FacebookReadFailure failure in new[] { FacebookReadFailure.Response, FacebookReadFailure.Response,
                FacebookReadFailure.Access, FacebookReadFailure.Access })
            {
                FacebookReadException ex = await Assert.ThrowsAsync<FacebookReadException>(async () => await reader.ReadAsync(Page).FirstAsync());
                Assert.AreEqual(failure, ex.Reason);
            }

            Assert.HasCount(5, responses.Requests);
            using CancellationTokenSource cancelled = new();
            cancelled.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(async () => await reader.ReadAsync(Page, cancelled.Token).FirstAsync());
            Assert.Throws<ArgumentException>(() => new ServiceCollection().AddScrapeCreatorsFacebook("invalid\nkey"));
            Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddScrapeCreatorsFacebook(Key).AddScrapeCreatorsFacebook(Key));
        }

        [TestMethod]
        public async Task MixedAlbumsKeepOriginalPhotosButExcludeThumbnailsAndPreviews()
        {
            var post = new
            {
                author = new { id = "125" }, id = "mixed", parent_publication_time = "2025-04-07T12:34:56Z", url = Page,
                videoDetails = new { thumbnailUrl = "https://photos.fbcdn.net/poster?v=1" },
                link_attachment = new { image_url = "https://photos.fbcdn.net/link" },
                images = new[] { First, "https://photos.fbcdn.net/poster?v=2", "https://photos.fbcdn.net/link", Second }
            };
            Responses responses = new(Json(Profile), Json(new { success = true, posts = new[] { post } }),
                Photo("image/jpeg", [255, 216, 255, 1]), Photo("image/jpeg", [255, 216, 255, 2]));
            await using ServiceProvider host = Host(responses);
            IFacebookPageReader reader = host.GetRequiredService<IFacebookPageReader>();
            FacebookPublication item = (await reader.ReadAsync(Page).FirstAsync()).Posts.Single();
            Assert.IsTrue(item.UnsupportedMedia);
            Assert.HasCount(2, item.Photos);
            foreach (FacebookPhoto photo in item.Photos)
            {
                await reader.DownloadAsync(photo);
            }
            Assert.AreEqual(First, responses.Requests[2].AbsoluteUri);
            Assert.AreEqual(Second, responses.Requests[3].AbsoluteUri);
        }

        [TestMethod]
        public async Task PreviewAttachmentsAndUnsupportedImageBytesAreExplicit()
        {
            var fields = new { id = "125" };
            object[] posts = [
                new { author = fields, id = "1", parent_publication_time = "2025-04-07T12:34:56+00:00", url = Page, link_attachment = new { url = Page }, image = First },
                new { author = fields, id = "2", parent_publication_time = "2025-04-07T12:34:56+00:00", url = Page, videoDetails = new { src = "v" }, image = First },
                new { author = fields, id = "3", parent_publication_time = "2025-04-07T12:34:56+00:00", url = Page, image = First }];
            Responses responses = new(Json(Profile), Json(new { success = true, posts }), Photo("image/jpeg", [1, 2, 3, 4]));
            await using ServiceProvider host = Host(responses);
            IFacebookPageReader reader = host.GetRequiredService<IFacebookPageReader>();
            FacebookPostBatch batch = await reader.ReadAsync(Page).FirstAsync();
            Assert.IsTrue(batch.Posts.Take(2).All(p => p.UnsupportedMedia && p.Photos.Count == 0));
            FacebookPhoto photo = batch.Posts[2].Photos.Single();
            await Assert.ThrowsAsync<FacebookReadException>(() => reader.DownloadAsync(photo));
        }
    }
}
