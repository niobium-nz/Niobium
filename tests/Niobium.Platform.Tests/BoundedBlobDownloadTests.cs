using System.Net;
using System.Net.Http.Headers;
using Azure;
using Azure.Core.Pipeline;
using Azure.Storage.Blobs;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Niobium.File.Blob;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class BoundedBlobDownloadTests
{
    [TestMethod]
    [DataRow(0)]
    [DataRow(4)]
    public async Task ReturnsExactVersionAtOrBelowTheLimit(int length)
    {
        byte[] expected = [.. Enumerable.Range(1, length).Select(n => (byte)n)];
        using Fixture http = new(expected, length);
        using HttpClient client = new(http);
        Stream? result = await BoundedBlobDownload.ReadAsync(Create(client), 4, default);
        Assert.IsNotNull(result);
        await using (result)
        {
            Assert.AreEqual(0, result.Position);
            using MemoryStream seen = new();
            await result.CopyToAsync(seen);
            CollectionAssert.AreEqual(expected, seen.ToArray());
        }

        Assert.AreEqual(1, http.PropertiesReads);
        Assert.AreEqual(1, http.BodyRequests);
        Assert.IsTrue(http.BodyWasDisposed);
    }

    [TestMethod]
    public async Task RejectsLargerContentBeforeRequestingTheBody()
    {
        using Fixture http = new([1, 2, 3, 4, 5], 5);
        using HttpClient client = new(http);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => BoundedBlobDownload.ReadAsync(Create(client), 4, default));
        Assert.AreEqual(1, http.PropertiesReads);
        Assert.AreEqual(0, http.BodyRequests);
    }

    [TestMethod]
    public async Task MissingBlobReturnsNull()
    {
        using Fixture http = new([], 0, missing: true);
        using HttpClient client = new(http);
        Assert.IsNull(await BoundedBlobDownload.ReadAsync(Create(client), 4, default));
        Assert.AreEqual(1, http.PropertiesReads);
        Assert.AreEqual(0, http.BodyRequests);
    }

    [TestMethod]
    public async Task ChangedVersionDoesNotRetryWithoutTheCondition()
    {
        using Fixture http = new([1, 2, 3, 4], 4, changed: true);
        using HttpClient client = new(http);
        RequestFailedException error = await Assert.ThrowsExactlyAsync<RequestFailedException>(
            () => BoundedBlobDownload.ReadAsync(Create(client), 4, default));
        Assert.AreEqual(412, error.Status);
        Assert.AreEqual(1, http.PropertiesReads);
        Assert.AreEqual(1, http.BodyRequests);
    }

    [TestMethod]
    public async Task InconsistentLengthRejectsAndDisposesTheBody()
    {
        using Fixture http = new([1, 2, 3], 4);
        using HttpClient client = new(http);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => BoundedBlobDownload.ReadAsync(Create(client), 4, default));
        Assert.AreEqual(1, http.BodyRequests);
        Assert.IsTrue(http.BodyWasDisposed);
    }

    [TestMethod]
    public async Task RejectsCanceledReadBeforeCallingStorage()
    {
        using Fixture http = new([1], 1);
        using HttpClient client = new(http);
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => BoundedBlobDownload.ReadAsync(Create(client), 4, new CancellationToken(true)));
        Assert.AreEqual(0, http.PropertiesReads);
        Assert.AreEqual(0, http.BodyRequests);
    }

    private static BlobClient Create(HttpClient client)
    {
        BlobClientOptions options = new() { Transport = new HttpClientTransport(client) };
        options.Retry.MaxRetries = 0;
        return new BlobClient(new Uri("https://synthetic.blob.core.windows.net/container/fixture"), options);
    }

    private sealed class Fixture(byte[] body, long storedLength, bool missing = false, bool changed = false) : HttpMessageHandler
    {
        private const string Version = "\"test-version-one\"";

        public int PropertiesReads { get; private set; }
        public int BodyRequests { get; private set; }
        public bool BodyWasDisposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.AreEqual("synthetic.blob.core.windows.net", request.RequestUri!.Host);
            bool head = request.Method == HttpMethod.Head;
            if (head)
            {
                PropertiesReads++;
                if (missing)
                {
                    return Task.FromResult(Error(HttpStatusCode.NotFound, "BlobNotFound"));
                }
            }
            else
            {
                BodyRequests++;
                Assert.AreEqual(HttpMethod.Get, request.Method);
                Assert.AreEqual(Version, request.Headers.IfMatch.Single().Tag);
                if (changed)
                {
                    return Task.FromResult(Error(HttpStatusCode.PreconditionFailed, "ConditionNotMet"));
                }
            }

            HttpContent content = head ? new ByteArrayContent([]) : new StreamContent(new TrackedBody(body, () => BodyWasDisposed = true));
            content.Headers.ContentLength = head ? storedLength : body.LongLength;
            content.Headers.LastModified = DateTimeOffset.UnixEpoch;
            HttpResponseMessage response = new(HttpStatusCode.OK) { Content = content };
            response.Headers.ETag = new EntityTagHeaderValue(Version);
            response.Headers.Add("x-ms-blob-type", "BlockBlob");
            return Task.FromResult(response);
        }

        private static HttpResponseMessage Error(HttpStatusCode status, string code)
        {
            HttpResponseMessage response = new(status) { Content = new ByteArrayContent([]) };
            response.Headers.Add("x-ms-error-code", code);
            return response;
        }
    }

    private sealed class TrackedBody(byte[] bytes, Action closed) : MemoryStream(bytes)
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                closed();
            }

            base.Dispose(disposing);
        }
    }
}
