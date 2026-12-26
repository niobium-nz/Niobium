using Azure;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Data.Tables;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Niobium.Database.StorageTable;
using Niobium.Identity;
using System.Net;
using System.Text;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class RepositoryFailureTests
{
    [TestMethod]
    public async Task ActualTableSdkClassifiesSingleAttemptDuplicateAndStaleVersion()
    {
        using HttpClient http = new(new FixtureHandler((request, _) => Task.FromResult(
            Error(request.Method == HttpMethod.Post ? HttpStatusCode.Conflict : HttpStatusCode.PreconditionFailed,
                request.Method == HttpMethod.Post ? "EntityAlreadyExists" : "UpdateConditionNotSatisfied"))));
        CloudTableRepository<Row> repository = new(new FixtureFactory(CreateClient(http), true, true), NullLogger<CloudTableRepository<Row>>.Instance);
        Row row = new() { Partition = "p", Key = "k", Version = "old" };

        RepositoryFailureException duplicate = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() => repository.CreateAsync([row]));
        Assert.AreEqual(RepositoryFailureKind.AlreadyExists, duplicate.Kind);
        Assert.AreEqual(RepositoryWriteOutcome.NotCommitted, duplicate.WriteOutcome);
        RepositoryFailureException stale = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() => repository.UpdateAsync([row]));
        Assert.AreEqual(RepositoryFailureKind.StaleVersion, stale.Kind);
        Assert.AreEqual(RepositoryWriteOutcome.NotCommitted, stale.WriteOutcome);
    }

    [TestMethod]
    public async Task LegacyExceptionAndUnprovenRetryHistoryRemainDistinct()
    {
        using HttpClient http = new(new FixtureHandler((_, _) => Task.FromResult(Error(HttpStatusCode.Conflict, "EntityAlreadyExists"))));
        Row row = new() { Partition = "p", Key = "k" };
        CloudTableRepository<Row> legacy = new(new FixtureFactory(CreateClient(http), false, false), NullLogger<CloudTableRepository<Row>>.Instance);
        await Assert.ThrowsExactlyAsync<RequestFailedException>(() => legacy.CreateAsync([row]));

        CloudTableRepository<Row> custom = new(new FixtureFactory(CreateClient(http), true, false), NullLogger<CloudTableRepository<Row>>.Instance);
        RepositoryFailureException conflict = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() => custom.CreateAsync([row]));
        Assert.AreEqual(RepositoryFailureKind.AlreadyExists, conflict.Kind);
        Assert.AreEqual(RepositoryWriteOutcome.PossiblyCommitted, conflict.WriteOutcome);
    }

    [TestMethod]
    public async Task DerivedRepositorySubstitutionDoesNotInheritFactoryCertainty()
    {
        using HttpClient http = new(new FixtureHandler((_, _) => Task.FromResult(Error(HttpStatusCode.Conflict, "EntityAlreadyExists"))));
        TableServiceClient service = CreateClient(http);
        CloudTableRepository<Row> derived = new SubstitutedRepository(new FixtureFactory(service, true, true), service.GetTableClient("Row"));
        RepositoryFailureException conflict = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(
            () => derived.CreateAsync([new Row { Partition = "p", Key = "k" }]));
        Assert.AreEqual(RepositoryFailureKind.AlreadyExists, conflict.Kind);
        Assert.AreEqual(RepositoryWriteOutcome.PossiblyCommitted, conflict.WriteOutcome);
    }

    [TestMethod]
    public async Task BeforeSubmissionCancellationAndUnknownReplayDeleteAreNotConfused()
    {
        int requests = 0;
        using HttpClient http = new(new FixtureHandler((_, _) =>
        {
            requests++;
            return Task.FromResult(Error(HttpStatusCode.NotFound, "ResourceNotFound"));
        }));
        CloudTableRepository<Row> repository = new(new FixtureFactory(CreateClient(http), true, false), NullLogger<CloudTableRepository<Row>>.Instance);
        Row row = new() { Partition = "p", Key = "k", Version = "old" };
        RepositoryFailureException cancelled = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(
            () => repository.CreateAsync([row], cancellationToken: new CancellationToken(true)));
        Assert.AreEqual(RepositoryFailureKind.Cancelled, cancelled.Kind);
        Assert.AreEqual(RepositoryWriteOutcome.NotCommitted, cancelled.WriteOutcome);
        Assert.AreEqual(0, requests);
        RepositoryFailureException missing = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() => repository.DeleteAsync([row]));
        Assert.AreEqual(RepositoryFailureKind.Missing, missing.Kind);
        Assert.AreEqual(RepositoryWriteOutcome.PossiblyCommitted, missing.WriteOutcome);
        Assert.AreEqual(1, requests);
    }

    [TestMethod]
    public async Task LostResponseAndCancellationAfterSubmissionNeverProveNoWrite()
    {
        Row row = new() { Partition = "p", Key = "k" };
        using HttpClient lost = new(new FixtureHandler((_, _) => throw new HttpRequestException("synthetic lost response")));
        CloudTableRepository<Row> repository = new(new FixtureFactory(CreateClient(lost), true, true), NullLogger<CloudTableRepository<Row>>.Instance);
        RepositoryFailureException failure = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() => repository.CreateAsync([row]));
        Assert.AreEqual(RepositoryFailureKind.Unavailable, failure.Kind);
        Assert.AreEqual(RepositoryWriteOutcome.PossiblyCommitted, failure.WriteOutcome);

        using CancellationTokenSource stop = new();
        using HttpClient cancelled = new(new FixtureHandler((_, _) =>
        {
            stop.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(stop.Token);
        }));
        repository = new(new FixtureFactory(CreateClient(cancelled), true, true), NullLogger<CloudTableRepository<Row>>.Instance);
        RepositoryFailureException cancel = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() => repository.CreateAsync([row], cancellationToken: stop.Token));
        Assert.AreEqual(RepositoryWriteOutcome.PossiblyCommitted, cancel.WriteOutcome);
    }

    [TestMethod]
    public async Task ActualSingleMissingDeleteAndReadFailureAreClassified()
    {
        using HttpClient http = new(new FixtureHandler((request, _) => Task.FromResult(request.Method == HttpMethod.Delete
            ? Error(HttpStatusCode.NotFound, "ResourceNotFound")
            : Error(HttpStatusCode.ServiceUnavailable, "ServerBusy"))));
        CloudTableRepository<Row> repository = new(new FixtureFactory(CreateClient(http), true, true), NullLogger<CloudTableRepository<Row>>.Instance);
        Row row = new() { Partition = "p", Key = "k", Version = "old" };
        await repository.DeleteAsync([row]);
        RepositoryFailureException unavailable = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() => repository.RetrieveAsync("p", "k"));
        Assert.AreEqual(RepositoryFailureKind.Unavailable, unavailable.Kind);
        Assert.AreEqual(RepositoryWriteOutcome.NotApplicable, unavailable.WriteOutcome);
    }

    [TestMethod]
    public async Task BatchEarlierSuccessMakesLaterRejectionPossiblyCommitted()
    {
        BatchClient client = new(2);
        CloudTableRepository<Row> repository = new(new FixtureFactory(new BatchService(client), true, true), NullLogger<CloudTableRepository<Row>>.Instance);
        Row[] rows = [new() { Partition = "p1", Key = "k1" }, new() { Partition = "p2", Key = "k2" }];
        RepositoryFailureException failure = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() => repository.CreateAsync(rows));
        Assert.AreEqual(RepositoryFailureKind.AlreadyExists, failure.Kind);
        Assert.AreEqual(RepositoryWriteOutcome.PossiblyCommitted, failure.WriteOutcome);
        Assert.AreEqual(2, client.Requests);
        CollectionAssert.AreEqual(new[] { "p1" }, client.Confirmed.ToArray());

        BatchClient rejectedFirst = new(1);
        repository = new(new FixtureFactory(new BatchService(rejectedFirst), true, true), NullLogger<CloudTableRepository<Row>>.Instance);
        RepositoryFailureException rejected = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() => repository.CreateAsync(rows));
        Assert.AreEqual(RepositoryWriteOutcome.NotCommitted, rejected.WriteOutcome);
        Assert.AreEqual(0, rejectedFirst.Confirmed.Count);
    }

    [TestMethod]
    public async Task ActualSdkAtomicBatchRejectionAndIncompleteSuccessAreDistinct()
    {
        using HttpClient http = new(new FixtureHandler((request, _) =>
        {
            Assert.IsTrue(request.RequestUri!.AbsolutePath.EndsWith("$batch", StringComparison.Ordinal));
            return Task.FromResult(BatchResponse(409, "EntityAlreadyExists"));
        }));
        CloudTableRepository<Row> repository = new(new FixtureFactory(CreateClient(http), true, true), NullLogger<CloudTableRepository<Row>>.Instance);
        Row[] rows = [new() { Partition = "p", Key = "k1" }, new() { Partition = "p", Key = "k2" }];
        RepositoryFailureException rejection = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() => repository.CreateAsync(rows));
        Assert.AreEqual(RepositoryFailureKind.AlreadyExists, rejection.Kind, rejection.InnerException?.ToString());
        Assert.AreEqual(RepositoryWriteOutcome.NotCommitted, rejection.WriteOutcome);

        using HttpClient stale = new(new FixtureHandler((_, _) => Task.FromResult(BatchResponse(412, "UpdateConditionNotSatisfied"))));
        repository = new(new FixtureFactory(CreateClient(stale), true, true), NullLogger<CloudTableRepository<Row>>.Instance);
        rows[0].Version = rows[1].Version = "old";
        RepositoryFailureException version = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() => repository.UpdateAsync(rows));
        Assert.AreEqual(RepositoryFailureKind.StaleVersion, version.Kind);
        Assert.AreEqual(RepositoryWriteOutcome.NotCommitted, version.WriteOutcome);

        using HttpClient incomplete = new(new FixtureHandler((_, _) => Task.FromResult(BatchResponse(204, null))));
        repository = new(new FixtureFactory(CreateClient(incomplete), true, true), NullLogger<CloudTableRepository<Row>>.Instance);
        RepositoryFailureException uncertain = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() => repository.CreateAsync(rows));
        Assert.AreEqual(RepositoryWriteOutcome.PossiblyCommitted, uncertain.WriteOutcome);
    }

    [TestMethod]
    public void UncertainAggregateCannotProveDefinitiveRejection()
    {
        Exception nested = new AggregateException(new RequestFailedException(409, "fixture", "EntityAlreadyExists", null));
        RepositoryFailureException failure = StorageTableFailure.Write(nested, false, true, true);
        Assert.AreEqual(RepositoryFailureKind.Unknown, failure.Kind);
        Assert.AreEqual(RepositoryWriteOutcome.PossiblyCommitted, failure.WriteOutcome);
    }

    [TestMethod]
    public async Task BuiltInOptInSeparatesReadAndSingleAttemptWriteClientCache()
    {
        StorageTableOptions options = new() { FullyQualifiedDomainName = "https://fixture.table.core.windows.net", ReportSemanticFailures = true, MaxRetries = 3 };
        AzureTableClientFactory factory = new(Options.Create(options), new ConfigurationBuilder().Build(),
            new Lazy<IAuthenticator>(() => throw new InvalidOperationException("No live authentication.")), new());
        Assert.IsTrue(factory.ReportSemanticFailures);
        Assert.IsTrue(factory.GuaranteesSingleAttemptWrites);
        TableServiceClient read = await factory.CreateClientAsync([DatabasePermissions.Query], "Row");
        TableServiceClient write = await factory.CreateClientAsync([DatabasePermissions.Add], "Row");
        Assert.AreNotSame(read, write);
        Assert.AreSame(write, await factory.CreateClientAsync([DatabasePermissions.Update], "Row"));
    }

    private static TableServiceClient CreateClient(HttpClient http)
    {
        TableClientOptions options = new() { Transport = new HttpClientTransport(http) };
        options.Retry.MaxRetries = 0;
        return new TableServiceClient(new Uri("https://fixture.table.core.windows.net"), new AzureSasCredential("sv=2022-11-02&sig=fixture"), options);
    }

    private static HttpResponseMessage BatchResponse(int status, string? code)
    {
        string reason = status switch { 409 => "Conflict", 412 => "Precondition Failed", _ => "No Content" };
        string body = code == null ? "" : $$$$"""{"odata.error":{"code":"{{{{code}}}}","message":{"lang":"en-US","value":"synthetic transaction rejection"}}}""";
        string receipt =
            "--batchresponse_fixture\r\nContent-Type: multipart/mixed; boundary=changesetresponse_fixture\r\n\r\n"
            + "--changesetresponse_fixture\r\nContent-Type: application/http\r\nContent-Transfer-Encoding: binary\r\nContent-ID: 0\r\n\r\n"
            + $"HTTP/1.1 {status} {reason}\r\n"
            + (code == null ? "ETag: \"fixture\"\r\n" : $"Content-Type: application/json\r\nx-ms-error-code: {code}\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\n")
            + "\r\n" + body + "\r\n--changesetresponse_fixture--\r\n--batchresponse_fixture--\r\n";
        HttpResponseMessage response = new(HttpStatusCode.Accepted) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(receipt)) };
        response.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("multipart/mixed; boundary=batchresponse_fixture");
        return response;
    }

    private static HttpResponseMessage Error(HttpStatusCode status, string code)
    {
        HttpResponseMessage response = new(status)
        {
            Content = new StringContent($$$$"""{"odata.error":{"code":"{{{{code}}}}","message":{"lang":"en-US","value":"synthetic failure"}}}""",
                Encoding.UTF8, "application/json"),
        };
        response.Headers.Add("x-ms-error-code", code);
        return response;
    }

    private sealed class FixtureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request, cancellationToken);
    }

    private sealed class FixtureFactory(TableServiceClient client, bool typed, bool singleAttempt) : IAzureTableClientFactory
    {
        public bool ReportSemanticFailures => typed;
        public bool GuaranteesSingleAttemptWrites => singleAttempt;
        public Task<TableServiceClient> CreateClientAsync(IEnumerable<DatabasePermissions> permissions, string table, string? partition = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(client);
        }
    }

    private sealed class SubstitutedRepository(IAzureTableClientFactory factory, TableClient substitute)
        : CloudTableRepository<Row>(factory, NullLogger<CloudTableRepository<Row>>.Instance)
    {
        protected override Task<TableClient> GetTableAsync(DatabasePermissions permission, string? partition = null, CancellationToken cancellationToken = default)
            => Task.FromResult(substitute);
    }

    private sealed class BatchService(TableClient client) : TableServiceClient
    {
        public override TableClient GetTableClient(string tableName) => client;
    }

    private sealed class BatchClient(int rejectAt) : TableClient
    {
        public int Requests { get; private set; }
        public List<string> Confirmed { get; } = [];

        public override Task<Response<IReadOnlyList<Response>>> SubmitTransactionAsync(IEnumerable<TableTransactionAction> transactionActions,
            CancellationToken cancellationToken = default)
        {
            Requests++;
            if (Requests == rejectAt)
                throw new RequestFailedException(409, "synthetic duplicate", "EntityAlreadyExists", null);
            TableTransactionAction[] actions = [.. transactionActions];
            Confirmed.Add(actions[0].Entity.PartitionKey);
            return Task.FromResult(Response.FromValue<IReadOnlyList<Response>>(
                [.. actions.Select(_ => (Response)new Receipt())], new Receipt()));
        }
    }

    private sealed class Receipt : Response
    {
        public override int Status => 204;
        public override string ReasonPhrase => "No Content";
        public override Stream? ContentStream { get; set; }
        public override string ClientRequestId { get; set; } = "synthetic";
        public override void Dispose() { }
        protected override bool ContainsHeader(string name) => false;
        protected override IEnumerable<HttpHeader> EnumerateHeaders() => [];
        protected override bool TryGetHeader(string name, out string value) { value = ""; return false; }
        protected override bool TryGetHeaderValues(string name, out IEnumerable<string> values) { values = []; return false; }
    }

    public sealed class Row
    {
        [EntityKey(EntityKeyKind.PartitionKey)]
        public string Partition { get; set; } = "";
        [EntityKey(EntityKeyKind.RowKey)]
        public string Key { get; set; } = "";
        [EntityKey(EntityKeyKind.ETag)]
        public string? Version { get; set; }
    }
}
