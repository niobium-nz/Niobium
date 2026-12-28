using Azure;
using Azure.Core.Pipeline;
using Azure.Data.Tables;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Niobium.Database.StorageTable;
using System.Net;
using System.Text;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class RepositoryFailurePointReadTests
{
    private const string Entity = """{"odata.etag":"W/\"fixture\"","PartitionKey":"p","RowKey":"r","Value":"selected"}""";

    [TestMethod]
    public async Task ActualSdkPointReadRetainsPartitionProjectionAndETag()
    {
        List<string> requests = [];
        using HttpClient http = new(new Handler((request, _) =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            requests.Add(WebUtility.UrlDecode(request.RequestUri!.PathAndQuery));
            return Task.FromResult(Json(HttpStatusCode.OK, Entity));
        }));
        RecordingFactory factory = new(Client(http), true);
        CloudTableRepository<Row> repository = Repository(factory);
        Row? row = await repository.RetrieveAsync("p", "r", ["PartitionKey", "RowKey", "Value"]);
        Assert.IsNotNull(row);
        Assert.AreEqual("p", row.Partition);
        Assert.AreEqual("r", row.Key);
        Assert.AreEqual("selected", row.Value);
        Assert.AreEqual("W/\"fixture\"", row.Version);
        Assert.IsTrue(await repository.ExistsAsync("p", "r"));
        Assert.AreEqual(2, requests.Count);
        Assert.IsTrue(requests.All(r => r.Contains("PartitionKey='p',RowKey='r'", StringComparison.Ordinal)));
        StringAssert.Contains(requests[0], "$select=PartitionKey,RowKey,Value");
        StringAssert.Contains(requests[1], "$select=PartitionKey,RowKey");
        Assert.AreEqual(2, factory.Requests);
    }

    [TestMethod]
    public async Task ExplicitEntityAbsenceDoesNotProbeTableOrQuery()
    {
        int requests = 0;
        using HttpClient http = new(new Handler((_, _) =>
        {
            requests++;
            return Task.FromResult(Error(HttpStatusCode.NotFound, "EntityNotFound"));
        }));
        RecordingFactory factory = new(Client(http), true);
        CloudTableRepository<Row> repository = Repository(factory);
        Assert.IsNull(await repository.RetrieveAsync("p", "r"));
        Assert.IsFalse(await repository.ExistsAsync("p", "r"));
        Assert.AreEqual(2, requests);
        Assert.AreEqual(2, factory.Requests);
    }

    [TestMethod]
    [DataRow(404, "TableNotFound", RepositoryFailureKind.Unavailable)]
    [DataRow(404, "UnrecognizedNotFound", RepositoryFailureKind.Unknown)]
    [DataRow(401, "AuthenticationFailed", RepositoryFailureKind.AccessDenied)]
    [DataRow(403, "AuthorizationFailure", RepositoryFailureKind.AccessDenied)]
    [DataRow(503, "ServerBusy", RepositoryFailureKind.Unavailable)]
    public async Task PointFailuresAreTypedAndNeverReportedAsMissingRow(int status, string code, RepositoryFailureKind expected)
    {
        int requests = 0;
        using HttpClient http = new(new Handler((_, _) =>
        {
            requests++;
            return Task.FromResult(Error((HttpStatusCode)status, code));
        }));
        RecordingFactory factory = new(Client(http), true);
        CloudTableRepository<Row> repository = Repository(factory);
        await FailBoth(repository, expected);
        Assert.AreEqual(2, requests);
        Assert.AreEqual(2, factory.Requests);
    }

    [TestMethod]
    public async Task GenericNotFoundNeedsOneCompleteExactKeyQueryUsingSameClient()
    {
        List<string> requests = [];
        using HttpClient http = new(new Handler((request, _) =>
        {
            string uri = WebUtility.UrlDecode(request.RequestUri!.PathAndQuery);
            requests.Add(uri);
            return Task.FromResult(uri.Contains("$filter=", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, """{"value":[]}""")
                : Error(HttpStatusCode.NotFound, "ResourceNotFound"));
        }));
        RecordingFactory factory = new(Client(http), true, "p'q");
        CloudTableRepository<Row> repository = Repository(factory);
        Assert.IsNull(await repository.RetrieveAsync("p'q", "r'z", ["Value"]));
        Assert.IsFalse(await repository.ExistsAsync("p'q", "r'z"));
        Assert.AreEqual(4, requests.Count);
        Assert.AreEqual(2, factory.Requests);
        foreach (int index in new[] { 1, 3 })
        {
            StringAssert.Contains(requests[index], "PartitionKey eq 'p''q' and RowKey eq 'r''z'");
            StringAssert.Contains(requests[index], "$top=2");
        }
        StringAssert.Contains(requests[1], "$select=Value");
        StringAssert.Contains(requests[3], "$select=PartitionKey,RowKey");
    }

    [TestMethod]
    public async Task ExactQueryMayObserveNewlyPresentRowAndRetainsMetadata()
    {
        int requests = 0;
        using HttpClient http = new(new Handler((request, _) =>
        {
            requests++;
            return Task.FromResult(WebUtility.UrlDecode(request.RequestUri!.Query).Contains("$filter=", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, "{\"value\":[" + Entity + "]}")
                : Error(HttpStatusCode.NotFound, "ResourceNotFound"));
        }));
        CloudTableRepository<Row> repository = Repository(new RecordingFactory(Client(http), true));
        Row? row = await repository.RetrieveAsync("p", "r", ["PartitionKey", "RowKey", "Value"]);
        Assert.IsNotNull(row);
        Assert.AreEqual("selected", row.Value);
        Assert.AreEqual("W/\"fixture\"", row.Version);
        Assert.IsTrue(await repository.ExistsAsync("p", "r"));
        Assert.AreEqual(4, requests);
    }

    [TestMethod]
    [DataRow(404, "TableNotFound", RepositoryFailureKind.Unavailable)]
    [DataRow(404, "ResourceNotFound", RepositoryFailureKind.Unknown)]
    [DataRow(403, "AuthorizationFailure", RepositoryFailureKind.AccessDenied)]
    [DataRow(503, "ServerBusy", RepositoryFailureKind.Unavailable)]
    public async Task GenericNotFoundFollowedByDependencyFailureNeverMeansAbsence(int status, string code, RepositoryFailureKind expected)
    {
        int requests = 0;
        using HttpClient http = new(new Handler((request, _) =>
        {
            requests++;
            return Task.FromResult(WebUtility.UrlDecode(request.RequestUri!.Query).Contains("$filter=", StringComparison.Ordinal)
                ? Error((HttpStatusCode)status, code)
                : Error(HttpStatusCode.NotFound, "ResourceNotFound"));
        }));
        CloudTableRepository<Row> repository = Repository(new RecordingFactory(Client(http), true));
        await FailBoth(repository, expected);
        Assert.AreEqual(4, requests);
    }

    [TestMethod]
    [DataRow("continued")]
    [DataRow("multiple")]
    [DataRow("wrong-key")]
    [DataRow("missing-keys")]
    [DataRow("missing-value")]
    [DataRow("null-value")]
    [DataRow("invalid-shape")]
    [DataRow("duplicate-value")]
    [DataRow("case-alias")]
    [DataRow("provider-error")]
    [DataRow("provider-error-alias")]
    [DataRow("error-header")]
    public async Task IncompleteOrContradictoryExactQueryIsNotAbsence(string result)
    {
        int requests = 0;
        using HttpClient http = new(new Handler((request, _) =>
        {
            requests++;
            if (!WebUtility.UrlDecode(request.RequestUri!.Query).Contains("$filter=", StringComparison.Ordinal))
                return Task.FromResult(Error(HttpStatusCode.NotFound, "ResourceNotFound"));
            HttpResponseMessage response = Json(HttpStatusCode.OK, result switch
            {
                "multiple" => "{\"value\":[" + Entity + "," + Entity + "]}",
                "wrong-key" => "{\"value\":[" + Entity.Replace("\"RowKey\":\"r\"", "\"RowKey\":\"other\"", StringComparison.Ordinal) + "]}",
                "missing-keys" => """{"value":[{"Value":"selected"}]}""",
                "missing-value" => """{"unrelated":[]}""",
                "null-value" => """{"value":null}""",
                "invalid-shape" => """{"value":{}}""",
                "duplicate-value" => """{"value":[],"value":[]}""",
                "case-alias" => """{"value":[],"Value":[]}""",
                "provider-error" => """{"value":[],"odata.error":{"code":"TableNotFound","message":{"value":"synthetic"}}}""",
                "provider-error-alias" => """{"value":[],"ERROR":{"code":"TableNotFound"}}""",
                _ => """{"value":[]}""",
            });
            if (result == "error-header")
                response.Headers.Add("x-ms-error-code", "TableNotFound");
            if (result == "continued")
            {
                response.Headers.Add("x-ms-continuation-NextPartitionKey", "p");
                response.Headers.Add("x-ms-continuation-NextRowKey", "r");
            }
            return Task.FromResult(response);
        }));
        CloudTableRepository<Row> repository = Repository(new RecordingFactory(Client(http), true));
        await FailBoth(repository, RepositoryFailureKind.Unknown);
        Assert.AreEqual(4, requests);
    }

    [TestMethod]
    [DataRow("""{"PartitionKey":"other","RowKey":"r"}""")]
    [DataRow("""{"Value":"selected"}""")]
    [DataRow("""{"PartitionKey":"p","RowKey":"r","odata.error":{"code":"TableNotFound","message":{"value":"synthetic"}}}""")]
    [DataRow("""{"PartitionKey":"p","RowKey":"r","ERROR":{"code":"TableNotFound"}}""")]
    public async Task ContradictoryPointSuccessDoesNotEstablishPresence(string body)
    {
        using HttpClient http = new(new Handler((_, _) => Task.FromResult(Json(HttpStatusCode.OK, body))));
        CloudTableRepository<Row> repository = Repository(new RecordingFactory(Client(http), true));
        await FailBoth(repository, RepositoryFailureKind.Unknown);
    }

    [TestMethod]
    public async Task PositivePointWithProviderErrorHeaderIsUnknownButScalarErrorPropertyIsAllowed()
    {
        using HttpClient contradictory = new(new Handler((_, _) =>
        {
            HttpResponseMessage response = Json(HttpStatusCode.OK, Entity);
            response.Headers.Add("x-ms-error-code", "TableNotFound");
            return Task.FromResult(response);
        }));
        await FailBoth(Repository(new RecordingFactory(Client(contradictory), true)), RepositoryFailureKind.Unknown);

        using HttpClient ordinary = new(new Handler((_, _) =>
            Task.FromResult(Json(HttpStatusCode.OK, Entity[..^1] + ",\"Error\":\"ordinary scalar\"}"))));
        CloudTableRepository<Row> repository = Repository(new RecordingFactory(Client(ordinary), true));
        Assert.IsNotNull(await repository.RetrieveAsync("p", "r"));
        Assert.IsTrue(await repository.ExistsAsync("p", "r"));
    }

    [TestMethod]
    public async Task FactoryFailureCannotBeConfusedWithAbsenceAndCancellationPropagates()
    {
        using HttpClient unused = new(new Handler((_, _) => throw new InvalidOperationException("Unexpected request.")));
        RecordingFactory factory = new(Client(unused), true)
        {
            Failure = new RequestFailedException(404, "synthetic dependency", "EntityNotFound", null)
        };
        CloudTableRepository<Row> repository = Repository(factory);
        await FailBoth(repository, RepositoryFailureKind.Unknown);
        factory.Failure = null;
        await Assert.ThrowsAsync<OperationCanceledException>(() => repository.RetrieveAsync("p", "r", cancellationToken: new CancellationToken(true)));
        await Assert.ThrowsAsync<OperationCanceledException>(() => repository.ExistsAsync("p", "r", new CancellationToken(true)));

        using CancellationTokenSource source = new();
        int requests = 0;
        using HttpClient cancelled = new(new Handler((_, _) =>
        {
            requests++;
            source.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(source.Token);
        }));
        repository = Repository(new RecordingFactory(Client(cancelled), true));
        await Assert.ThrowsAsync<OperationCanceledException>(() => repository.RetrieveAsync("p", "r", cancellationToken: source.Token));
        Assert.AreEqual(1, requests);
    }

    [TestMethod]
    public async Task LegacyPointReadRetainsNullable404AndHttpWrapper()
    {
        int requests = 0;
        using HttpClient http = new(new Handler((_, _) =>
        {
            requests++;
            return Task.FromResult(Error(HttpStatusCode.NotFound, "TableNotFound"));
        }));
        CloudTableRepository<Row> legacy = Repository(new RecordingFactory(Client(http), false));
        Assert.IsNull(await legacy.RetrieveAsync("p", "r"));
        Assert.IsFalse(await legacy.ExistsAsync("p", "r"));
        Assert.AreEqual(2, requests);

        using HttpClient forbidden = new(new Handler((_, _) => Task.FromResult(Error(HttpStatusCode.Forbidden, "AuthorizationFailure"))));
        legacy = Repository(new RecordingFactory(Client(forbidden), false));
        HttpRequestException retrieve = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => legacy.RetrieveAsync("p", "r"));
        HttpRequestException exists = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => legacy.ExistsAsync("p", "r"));
        Assert.AreEqual(HttpStatusCode.Forbidden, retrieve.StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, exists.StatusCode);
        Assert.IsInstanceOfType<RequestFailedException>(retrieve.InnerException);
        Assert.IsInstanceOfType<RequestFailedException>(exists.InnerException);
    }

    private static async Task FailBoth(CloudTableRepository<Row> repository, RepositoryFailureKind expected)
    {
        RepositoryFailureException[] failures =
        [
            await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() => repository.RetrieveAsync("p", "r")),
            await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() => repository.ExistsAsync("p", "r"))
        ];
        foreach (RepositoryFailureException failure in failures)
        {
            Assert.AreEqual(expected, failure.Kind);
            Assert.AreEqual(RepositoryWriteOutcome.NotApplicable, failure.WriteOutcome);
        }
    }

    private static CloudTableRepository<Row> Repository(RecordingFactory factory)
        => new(factory, NullLogger<CloudTableRepository<Row>>.Instance);

    private static TableServiceClient Client(HttpClient http)
    {
        TableClientOptions options = new() { Transport = new HttpClientTransport(http) };
        options.Retry.MaxRetries = 0;
        return new TableServiceClient(new Uri("https://fixture.table.core.windows.net"), new AzureSasCredential("sv=2022-11-02&sig=fixture"), options);
    }

    private static HttpResponseMessage Error(HttpStatusCode status, string code)
    {
        HttpResponseMessage response = Json(status,
            $$$$"""{"odata.error":{"code":"{{{{code}}}}","message":{"lang":"en-US","value":"synthetic failure"}}}""");
        response.Headers.Add("x-ms-error-code", code);
        return response;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request, cancellationToken);
    }

    private sealed class RecordingFactory(TableServiceClient client, bool typed, string expectedPartition = "p") : IAzureTableClientFactory
    {
        public bool ReportSemanticFailures => typed;
        public int Requests { get; private set; }
        public Exception? Failure { get; set; }

        public Task<TableServiceClient> CreateClientAsync(IEnumerable<DatabasePermissions> permissions, string table, string? partition = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests++;
            Assert.AreEqual("Row", table);
            Assert.AreEqual(expectedPartition, partition);
            CollectionAssert.AreEqual(new[] { DatabasePermissions.Query }, permissions.ToArray());
            if (Failure != null)
                throw Failure;
            return Task.FromResult(client);
        }
    }

    public sealed class Row
    {
        [EntityKey(EntityKeyKind.PartitionKey)]
        public string Partition { get; set; } = "";
        [EntityKey(EntityKeyKind.RowKey)]
        public string Key { get; set; } = "";
        [EntityKey(EntityKeyKind.ETag)]
        public string? Version { get; set; }
        public string? Value { get; set; }
    }
}
