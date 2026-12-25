using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Niobium.SNS;
using Niobium.SNS.Facebook;

namespace Niobium.Platform.Tests
{
    [TestClass]
    public sealed class PublicFacebookProviderTests
    {
        private const string Page = "125";
        private const string Post = "98101";
        private const string Link = "https://www.facebook.com/123/posts/pfbidSynthetic";
        private const string PageUrl = "https://www.facebook.com/fictionalpage";
        private const string Photo1 = "https://photos.fbcdn.net/first?opaque=1";
        private const string Photo2 = "https://photos.fbcdn.net/second?opaque=2";
        private const string Key = "fixture-key-not-real";
        private const string Caption = "First line.\nSecond line with 🌿.";
        private static readonly DateTimeOffset Published = new(2025, 4, 7, 12, 34, 56, TimeSpan.Zero);
        private static readonly string ClientName = typeof(IFacebookPageReader).FullName!;
        private static readonly object Owner = new { id = Page };
        private static readonly string[] Photos = [Photo1, Photo2, Photo1];

        [TestMethod]
        public async Task BothReadersExposeMatchingPagePostAndOrderedMediaWithoutLeakingCursorsOrKeys()
        {
            HashSet<(string PageId, string PostId)> requested = [];
            List<string> captions = [];
            foreach (FacebookPageProvider provider in Enum.GetValues<FacebookPageProvider>())
            {
                object post = provider == FacebookPageProvider.ScrapeCreators
                    ? new { id = Post, author = Owner, parent_publication_time = Published, url = Link, text = Caption, images = Photos }
                    : new { post_id = Post, author = Owner, created_at = Published.ToUnixTimeSeconds(), url = Link, text = Caption, media = Photos.Select(Image) };

                using var transport = new Fixture(provider, Wire(Batch([post], "opaque+&?#")),
                    Photo("image/jpeg", [255, 216, 255, 77]), Photo("image/png", [137, 80, 78, 71, 13, 10, 26, 10, 88]),
                    Wire(Batch([post])));
                await using ServiceProvider host = Host(provider, transport);
                var reader = host.GetRequiredService<IFacebookPageReader>();

                await using var stream = reader.ReadByIdAsync(Page).GetAsyncEnumerator();
                Assert.IsTrue(await stream.MoveNextAsync());
                Assert.AreEqual(Page, stream.Current.PageId);
                Assert.IsTrue(stream.Current.HasMore);
                Assert.DoesNotContain("opaque", JsonSerializer.Serialize(stream.Current));
                var entry = stream.Current.Posts.Single();
                Assert.AreEqual(Post, entry.Id);
                Assert.AreEqual(Link, entry.Permalink);
                Assert.AreEqual(Published, entry.PublishedAt);
                Assert.AreEqual(Caption, entry.Text);
                Assert.IsFalse(entry.UnsupportedMedia);
                Assert.HasCount(2, entry.Photos);
                Assert.AreEqual("image/jpeg", (await reader.DownloadAsync(entry.Photos[0])).ContentType);
                Assert.AreEqual("image/png", (await reader.DownloadAsync(entry.Photos[1])).ContentType);
                captions.Add(entry.Text);
                requested.Add((stream.Current.PageId, entry.Id));

                Assert.IsTrue(await stream.MoveNextAsync());
                Assert.IsFalse(stream.Current.HasMore);
                requested.Add((stream.Current.PageId, stream.Current.Posts.Single().Id));
                Assert.IsFalse(await stream.MoveNextAsync());
                CollectionAssert.AreEqual(new[] { "/v1/facebook/profile/posts?pageId=125",
                    "/first?opaque=1", "/second?opaque=2", "/v1/facebook/profile/posts?pageId=125&cursor=opaque%2B%26%3F%23" },
                    transport.Requests.Select(uri => uri.PathAndQuery).ToArray());
            }

            Assert.HasCount(1, requested);
            CollectionAssert.AreEqual(new[] { Caption, Caption }, captions);
        }

        [TestMethod]
        public async Task ScrapeCreatorsPreservesAnExistingOpaqueStoryId()
        {
            object post = new { id = "legacy-opaque-id", author = Owner, parent_publication_time = Published, url = Link, text = Caption };
            using var transport = new Fixture(FacebookPageProvider.ScrapeCreators, Wire(Batch([post])));
            await using ServiceProvider host = Host(FacebookPageProvider.ScrapeCreators, transport);
            var reader = host.GetRequiredService<IFacebookPageReader>();
            var batch = await reader.ReadByIdAsync(Page).FirstAsync();
            Assert.AreEqual("legacy-opaque-id", batch.Posts.Single().Id);
        }

        [TestMethod]
        public async Task LurkDiscoversTheTimelineIdNotTheAdLibraryId()
        {
            using var transport = new Fixture(FacebookPageProvider.LurkApi,
                Wire(new { success = true, id = Page, page_id = "185", type = "page", url = PageUrl }),
                Wire(Batch([])));
            await using ServiceProvider host = Host(FacebookPageProvider.LurkApi, transport);
            var first = await host.GetRequiredService<IFacebookPageReader>().ReadAsync(PageUrl).FirstAsync();
            Assert.AreEqual(Page, first.PageId);
            CollectionAssert.AreEqual(new[] { "/v1/facebook/profile?url=" + Uri.EscapeDataString(PageUrl),
                "/v1/facebook/profile/posts?pageId=125" }, transport.Requests.Select(uri => uri.PathAndQuery).ToArray());
        }

        [TestMethod]
        public async Task LurkChecksNumericDiscoveryWithTheDocumentedProfileUrl()
        {
            const string profileUrl = "https://www.facebook.com/profile.php?id=" + Page;
            using var transport = new Fixture(FacebookPageProvider.LurkApi,
                Wire(new { success = true, id = Page, page_id = "185", type = "page", url = profileUrl }),
                Wire(Batch([])));
            await using ServiceProvider host = Host(FacebookPageProvider.LurkApi, transport);
            var reader = host.GetRequiredService<IFacebookPageReader>();
            var batch = await reader.ReadAsync(Page).FirstAsync();
            Assert.AreEqual(Page, batch.PageId);
            Assert.AreEqual("/v1/facebook/profile?url=" + Uri.EscapeDataString(profileUrl), transport.Requests[0].PathAndQuery);
            Assert.AreEqual("/v1/facebook/profile/posts?pageId=125", transport.Requests[1].PathAndQuery);
        }

        [TestMethod]
        [DataRow("personal", PageUrl)]
        [DataRow("page", "https://www.facebook.com/fakesource")]
        public async Task LurkDiscoveryRejectsPersonalAccountsAndUnexpectedPageIdentity(string type, string url)
        {
            using var transport = new Fixture(FacebookPageProvider.LurkApi,
                Wire(new { success = true, id = Page, page_id = "185", type, url }));
            await using ServiceProvider host = Host(FacebookPageProvider.LurkApi, transport);
            var ex = await Assert.ThrowsAsync<FacebookReadException>(async () =>
                await host.GetRequiredService<IFacebookPageReader>().ReadAsync(PageUrl).FirstAsync());
            Assert.AreEqual(FacebookReadFailure.Access, ex.Reason);
            Assert.HasCount(1, transport.Requests);
        }

        [TestMethod]
        public async Task LurkUsesOnlyTheOuterPageTimeAndOriginalPhotos()
        {
            object[] posts =
            [
                new { author = new { id = "185" }, post_id = "9001", created_at = 1 },
                new { post_id = "9002", created_at = 1 },
                new { author = Owner, post_id = "9003", isDraft = true, created_at = "bad" },
                new { author = Owner, post_id = "9004", isPublished = false, created_at = "bad" },
                new { author = Owner, post_id = "9005", isPrivate = true, created_at = "bad" },
                new { author = Owner, post_id = "9006", created_at = (long?)null,
                    shared_post = new { created_at = 123, author = Owner, text = "not the outer post" } },
                new { author = Owner, post_id = "9007", created_at = 253402300799L },
                new { author = Owner, post_id = "9008", created_at = Published.ToUnixTimeSeconds(), url = Link,
                    text = Caption, shared_post = new { created_at = 456, text = "not the outer post" },
                    media = new[] { Image("https://invalid.example/never-read") } },
                new { author = Owner, post_id = "9009", created_at = Published.ToUnixTimeSeconds(), url = Link,
                    text = Caption, link = new { image_url = "https://photos.fbcdn.net/preview?original=1" },
                    media = new object[] {
                        new { type = "image", id = "441", url = "https://www.facebook.com/photo/?fbid=441", image_url = Photo1 },
                        Image("https://photos.fbcdn.net/preview?other=1"),
                        Image("https://another-shard.fbcdn.net/transformed/preview"),
                        new { type = "video", image_url = "https://photos.fbcdn.net/thumb" },
                        Image("https://photos.fbcdn.net/thumb?other=1"),
                        new { type = "image", id = "442", url = "https://www.facebook.com/photo.php?fbid=442", image_url = Photo2 } } }
            ];

            using var transport = new Fixture(FacebookPageProvider.LurkApi, Wire(Batch(posts)),
                Photo("image/jpeg", [255, 216, 255, 1]), Photo("image/jpeg", [255, 216, 255, 2]));
            await using ServiceProvider host = Host(FacebookPageProvider.LurkApi, transport);
            var reader = host.GetRequiredService<IFacebookPageReader>();
            var batch = await reader.ReadByIdAsync(Page).FirstAsync();
            Assert.AreEqual(1, batch.UnverifiedTimes);
            Assert.HasCount(2, batch.Posts);
            Assert.AreEqual("9008", batch.Posts[0].Id);
            Assert.AreEqual(Published, batch.Posts[0].PublishedAt);
            Assert.AreEqual(Caption, batch.Posts[0].Text);
            Assert.IsTrue(batch.Posts[0].UnsupportedMedia);
            Assert.IsEmpty(batch.Posts[0].Photos);
            Assert.IsTrue(batch.Posts[1].UnsupportedMedia);
            Assert.HasCount(2, batch.Posts[1].Photos);
            foreach (var photo in batch.Posts[1].Photos)
            {
                await reader.DownloadAsync(photo);
            }

            CollectionAssert.AreEqual(new[] { Photo1, Photo2 }, transport.Requests.Skip(1).Select(uri => uri.AbsoluteUri).ToArray());
        }

        [TestMethod]
        [DataRow("bad", "https://photos.fbcdn.net/pic", FacebookReadFailure.Response)]
        [DataRow("98101", "https://photos.fbcdn.net.evil.example/pic", FacebookReadFailure.Media)]
        [DataRow("98101", "http://photos.fbcdn.net/pic", FacebookReadFailure.Media)]
        public async Task LurkRejectsAnUnverifiedPostIdentityAndBadPhotoOrigins(string postId, string photo, FacebookReadFailure reason)
        {
            object post = new { post_id = postId, author = Owner, created_at = Published.ToUnixTimeSeconds(),
                url = Link, media = new[] { Image(photo) } };
            using var transport = new Fixture(FacebookPageProvider.LurkApi, Wire(Batch([post])));
            await using ServiceProvider host = Host(FacebookPageProvider.LurkApi, transport);
            var ex = await Assert.ThrowsAsync<FacebookReadException>(async () =>
                await host.GetRequiredService<IFacebookPageReader>().ReadByIdAsync(Page).FirstAsync());
            Assert.AreEqual(reason, ex.Reason);
            Assert.DoesNotContain(photo, ex.ToString());
            Assert.HasCount(1, transport.Requests);
        }

        [TestMethod]
        [DataRow(403)]
        [DataRow(404)]
        [DataRow(429)]
        [DataRow(503)]
        public async Task LurkNeverTreatsAProviderFailureAsAnEmptyPageOrRetriesIt(int status)
        {
            using var transport = new Fixture(FacebookPageProvider.LurkApi, new HttpResponseMessage((HttpStatusCode)status));
            await using ServiceProvider host = Host(FacebookPageProvider.LurkApi, transport);
            var ex = await Assert.ThrowsAsync<FacebookReadException>(async () =>
                await host.GetRequiredService<IFacebookPageReader>().ReadByIdAsync(Page).FirstAsync());
            Assert.AreEqual(FacebookReadFailure.Access, ex.Reason);
            Assert.HasCount(1, transport.Requests);
            Assert.DoesNotContain(Key, ex.ToString());
        }

        [TestMethod]
        [DataRow(FacebookPageProvider.ScrapeCreators)]
        [DataRow(FacebookPageProvider.LurkApi)]
        public async Task RepeatedCursorIsRejectedAndNewEnumerationStartsAtRoot(FacebookPageProvider provider)
        {
            using var transport = new Fixture(provider, Wire(Batch([], "first")), Wire(Batch([], "second")),
                Wire(Batch([], "first")), Wire(Batch([])));
            await using ServiceProvider host = Host(provider, transport);
            var reader = host.GetRequiredService<IFacebookPageReader>();
            var ex = await Assert.ThrowsAsync<FacebookReadException>(async () => await reader.ReadByIdAsync(Page).ToListAsync());
            Assert.AreEqual(FacebookReadFailure.Pagination, ex.Reason);
            var root = await reader.ReadByIdAsync(Page).FirstAsync();
            Assert.IsFalse(root.HasMore);
            CollectionAssert.AreEqual(new[] { "?pageId=125", "?pageId=125&cursor=first", "?pageId=125&cursor=second", "?pageId=125" },
                transport.Requests.Select(uri => uri.Query).ToArray());
        }

        [TestMethod]
        public async Task LurkRedirectIsNotFollowedAndOneReaderIsSelected()
        {
            using var transport = new Fixture(FacebookPageProvider.LurkApi,
                new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
                {
                    Headers = { Location = new Uri("https://invalid.example/") }
                });
            await using ServiceProvider host = Host(FacebookPageProvider.LurkApi, transport);
            var reader = host.GetRequiredService<IFacebookPageReader>();
            Assert.Throws<ArgumentException>(() => { _ = reader.ReadByIdAsync(Page + "&url=other"); });
            await Assert.ThrowsAsync<FacebookReadException>(async () => await reader.ReadByIdAsync(Page).FirstAsync());
            Assert.HasCount(1, transport.Requests);

            HttpMessageHandler handler = host.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(ClientName);
            while (handler is DelegatingHandler outer)
            {
                Assert.IsNotInstanceOfType(outer, typeof(ResilienceHandler));
                handler = outer.InnerHandler!;
            }

            var sockets = (SocketsHttpHandler)handler;
            Assert.IsFalse(sockets.AllowAutoRedirect);
            Assert.IsFalse(sockets.UseCookies);
            Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddFacebookPageReader(default, Key));
            Assert.Throws<ArgumentException>(() => new ServiceCollection().AddFacebookPageReader(FacebookPageProvider.LurkApi, "invalid\nkey"));
            Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddFacebookPageReader(FacebookPageProvider.ScrapeCreators, Key)
                .AddFacebookPageReader(FacebookPageProvider.LurkApi, Key));
        }

        [TestMethod]
        public async Task NeutralFeedPreservesIdentityAndMediaAcrossBothProviders()
        {
            foreach (FacebookPageProvider provider in Enum.GetValues<FacebookPageProvider>())
            {
                object post = provider == FacebookPageProvider.ScrapeCreators
                    ? new { id = Post, author = Owner, parent_publication_time = Published, url = Link, text = Caption, images = new[] { Photo1 } }
                    : new { post_id = Post, author = Owner, created_at = Published.ToUnixTimeSeconds(), url = Link, text = Caption, media = new[] { Image(Photo1) } };
                using var fixture = new Fixture(provider, Wire(Batch([post])), Photo("image/jpeg", [255,216,255,77]));
                await using ServiceProvider host = Host(provider, fixture, neutral: true);
                ISocialFeedReader reader = host.GetRequiredService<ISocialFeedReader>();
                Assert.AreEqual(SocialChannel.Facebook, reader.Channel);
                Assert.AreEqual(SocialFeatures.PublicFeed | SocialFeatures.MediaDownload, reader.Features);
                Assert.IsNull(host.GetService<ISocialSender>());
                var batch = await reader.ReadKnownAsync(new(SocialChannel.Facebook, Page)).FirstAsync();
                var publication = batch.Publications.Single();
                Assert.AreEqual(Page, publication.Source.Id);
                Assert.AreEqual(Post, publication.Id);
                Assert.AreEqual(Published, publication.PublishedAt);
                Assert.AreEqual(Caption, publication.Text);
                Assert.AreEqual(Link, publication.Permalink);
                var media = publication.Media.Single();
                Assert.AreEqual("image/jpeg", (await reader.DownloadAsync(media)).ContentType);
                await Assert.ThrowsExactlyAsync<ArgumentException>(() => host.GetRequiredService<ISocialFeedReader>().DownloadAsync(media));
                Assert.AreEqual(2, fixture.Requests.Count);
            }
        }

        private static ServiceProvider Host(FacebookPageProvider provider, Fixture fixture, bool neutral = false)
        {
            ServiceCollection services = new();
            services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
            if (neutral)
                services.AddFacebookSocialFeed(provider, Key);
            else
                services.AddFacebookPageReader(provider, Key);
            services.AddHttpClient(ClientName).AddHttpMessageHandler(() => fixture);
            return services.BuildServiceProvider();
        }

        private static object Batch(object[] posts, string? cursor = null) => new { success = true, posts, cursor };
        private static object Image(string url) => new { type = "image", image_url = url };
        private static HttpResponseMessage Wire(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

        private static HttpResponseMessage Photo(string mime, byte[] data)
        {
            ByteArrayContent content = new(data);
            content.Headers.ContentType = new(mime);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        private sealed class Fixture(FacebookPageProvider provider, params HttpResponseMessage[] responses) : DelegatingHandler
        {
            public List<Uri> Requests { get; } = [];

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Uri address = request.RequestUri!;
                Assert.AreEqual(HttpMethod.Get, request.Method);
                Assert.AreEqual(Uri.UriSchemeHttps, address.Scheme);
                Assert.IsFalse(request.Headers.Contains("Cookie"));
                if (address.Host == "photos.fbcdn.net")
                {
                    Assert.IsFalse(request.Headers.Contains("x-api-key"));
                }
                else
                {
                    Assert.AreEqual(provider == FacebookPageProvider.ScrapeCreators ? "api.scrapecreators.com" : "api.lurkapi.com", address.Host);
                    Assert.AreEqual(Key, request.Headers.GetValues("x-api-key").Single());
                }

                Requests.Add(address);
                return Task.FromResult(responses[Requests.Count - 1]);
            }
        }
    }
}
