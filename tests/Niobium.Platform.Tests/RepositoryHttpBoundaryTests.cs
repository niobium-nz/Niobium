using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Niobium.Platform.Functions;

namespace Niobium.Platform.Tests;

[TestClass]
[DoNotParallelize]
public sealed class RepositoryHttpBoundaryTests
{
    private const string PrivateDetail = "synthetic-provider-message-containing-private-row-and-credential";

    [TestMethod]
    [DataRow(RepositoryFailureKind.Unknown, RepositoryWriteOutcome.PossiblyCommitted)]
    [DataRow(RepositoryFailureKind.AlreadyExists, RepositoryWriteOutcome.NotCommitted)]
    [DataRow(RepositoryFailureKind.Conflict, RepositoryWriteOutcome.PossiblyCommitted)]
    [DataRow(RepositoryFailureKind.StaleVersion, RepositoryWriteOutcome.NotCommitted)]
    [DataRow(RepositoryFailureKind.Missing, RepositoryWriteOutcome.NotApplicable)]
    [DataRow(RepositoryFailureKind.Rejected, RepositoryWriteOutcome.NotCommitted)]
    [DataRow(RepositoryFailureKind.AccessDenied, RepositoryWriteOutcome.NotApplicable)]
    [DataRow(RepositoryFailureKind.Unavailable, RepositoryWriteOutcome.PossiblyCommitted)]
    [DataRow(RepositoryFailureKind.Cancelled, RepositoryWriteOutcome.PossiblyCommitted)]
    public async Task UnhandledFailureUsesFixedUnavailableResponseAndSafeStructuredLogs(RepositoryFailureKind kind, RepositoryWriteOutcome outcome)
    {
        CaptureLogger logger = new();
        ErrorHandlingMiddleware middleware = new(logger);
        using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        DefaultHttpContext context = CreateContext(services);
        FixtureTrailersFeature trailers = new();
        context.Features.Set<IHttpResponseTrailersFeature>(trailers);
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Access-Control-Allow-Origin"] = "https://outer.example.invalid";
        await middleware.InvokeAsync(context, async ctx =>
        {
            ctx.Response.StatusCode = 201;
            ctx.Response.ContentLength = 123;
            ctx.Response.Headers["Retry-After"] = "2";
            ctx.Response.Headers["WWW-Authenticate"] = "Bearer realm=synthetic";
            ctx.Response.Headers["Location"] = "/private/" + PrivateDetail;
            ctx.Response.Headers["ETag"] = "\"" + PrivateDetail + "\"";
            ctx.Response.Headers["Set-Cookie"] = "synthetic=" + PrivateDetail;
            ctx.Response.Headers["Content-Encoding"] = "gzip";
            ctx.Response.Headers["X-Entity-Id"] = PrivateDetail;
            ctx.Response.DeclareTrailer("X-Stale-Receipt");
            ctx.Response.AppendTrailer("X-Stale-Receipt", PrivateDetail);
            ctx.Response.Headers["X-Content-Type-Options"] = PrivateDetail;
            await ctx.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(PrivateDetail));
            throw Failure(kind, outcome);
        });

        await AssertUnavailable(context);
        Assert.IsFalse(context.Response.Headers.ContainsKey("Retry-After"));
        Assert.IsFalse(context.Response.Headers.ContainsKey("WWW-Authenticate"));
        foreach (string stale in new[] { "Location", "ETag", "Set-Cookie", "Content-Encoding", "X-Entity-Id", "Trailer" })
            Assert.IsFalse(context.Response.Headers.ContainsKey(stale), stale);
        Assert.AreEqual(0, trailers.Trailers.Count);
        Assert.AreEqual("nosniff", context.Response.Headers["X-Content-Type-Options"].ToString());
        Assert.AreEqual("https://outer.example.invalid", context.Response.Headers["Access-Control-Allow-Origin"].ToString());
        Assert.AreEqual(1, logger.Entries.Count);
        Assert.IsNull(logger.Entries[0].Exception);
        StringAssert.Contains(logger.Entries[0].Message, kind.ToString());
        StringAssert.Contains(logger.Entries[0].Message, outcome.ToString());
        Assert.IsFalse(logger.Entries[0].Message.Contains(PrivateDetail, StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AbortedOrStartedResponsePropagatesSanitizedFailureWithoutWritingOrLosingOutcome(bool cancelled)
    {
        CaptureLogger logger = new();
        ErrorHandlingMiddleware middleware = new(logger);
        using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        DefaultHttpContext context = CreateContext(services);
        using CancellationTokenSource cancellation = new();
        if (cancelled)
        {
            cancellation.Cancel();
            context.RequestAborted = cancellation.Token;
        }
        else
        {
            context.Features.Set<IHttpResponseFeature>(new StartedResponseFeature());
        }
        context.Response.StatusCode = 202;
        RepositoryFailureException reported = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() =>
            middleware.InvokeAsync(context, _ => Task.FromException(Failure(RepositoryFailureKind.Cancelled, RepositoryWriteOutcome.PossiblyCommitted))));
        Assert.AreEqual(RepositoryFailureKind.Cancelled, reported.Kind);
        Assert.AreEqual(RepositoryWriteOutcome.PossiblyCommitted, reported.WriteOutcome);
        Assert.IsNull(reported.InnerException);
        Assert.AreEqual(202, context.Response.StatusCode);
        Assert.AreEqual(0L, context.Response.Body.Length);
        Assert.IsFalse(context.Response.Headers.ContainsKey("Retry-After"));
        Assert.AreEqual(1, logger.Entries.Count);
        Assert.IsNull(logger.Entries[0].Exception);
    }

    [TestMethod]
    public async Task DownstreamNonSeekableBufferCannotReceiveAppendedErrorJson()
    {
        CaptureLogger logger = new();
        ErrorHandlingMiddleware middleware = new(logger);
        using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        DefaultHttpContext context = CreateContext(services);
        using NonSeekableBuffer buffer = new();
        byte[] buffered = Encoding.UTF8.GetBytes(PrivateDetail);
        RepositoryFailureException propagated = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() =>
            middleware.InvokeAsync(context, async ctx =>
            {
                ctx.Response.Body = buffer;
                await buffer.WriteAsync(buffered);
                throw Failure(RepositoryFailureKind.Unavailable, RepositoryWriteOutcome.PossiblyCommitted);
            }));
        Assert.AreEqual(RepositoryWriteOutcome.PossiblyCommitted, propagated.WriteOutcome);
        Assert.IsNull(propagated.InnerException);
        CollectionAssert.AreEqual(buffered, buffer.ToArray());
        Assert.AreEqual(1, logger.Entries.Count);
        Assert.IsNull(logger.Entries[0].Exception);
    }

    [TestMethod]
    public async Task PendingPipeWriterBytesCannotBeCombinedWithErrorJson()
    {
        CaptureLogger logger = new();
        ErrorHandlingMiddleware middleware = new(logger);
        using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        DefaultHttpContext context = CreateContext(services);
        byte[] buffered = Encoding.UTF8.GetBytes(PrivateDetail);
        RepositoryFailureException propagated = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() =>
            middleware.InvokeAsync(context, ctx =>
            {
                buffered.AsSpan().CopyTo(ctx.Response.BodyWriter.GetSpan(buffered.Length));
                ctx.Response.BodyWriter.Advance(buffered.Length);
                return Task.FromException(Failure(RepositoryFailureKind.Unknown, RepositoryWriteOutcome.PossiblyCommitted));
            }));
        Assert.AreEqual(RepositoryWriteOutcome.PossiblyCommitted, propagated.WriteOutcome);
        Assert.IsNull(propagated.InnerException);
        Assert.AreEqual(0L, context.Response.Body.Length);
        Assert.AreEqual((long)buffered.Length, context.Response.BodyWriter.UnflushedBytes);
        Assert.AreEqual(1, logger.Entries.Count);
        Assert.IsNull(logger.Entries[0].Exception);
        await context.Response.BodyWriter.CompleteAsync();
    }

    [TestMethod]
    public async Task PopulatedReadOnlyTrailersRefuseAnUnsafeReplacement()
    {
        CaptureLogger logger = new();
        ErrorHandlingMiddleware middleware = new(logger);
        using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        DefaultHttpContext context = CreateContext(services);
        HeaderDictionary headers = new() { ["X-Stale-Receipt"] = PrivateDetail };
        headers.IsReadOnly = true;
        context.Features.Set<IHttpResponseTrailersFeature>(new FixtureTrailersFeature { Trailers = headers });
        RepositoryFailureException propagated = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() =>
            middleware.InvokeAsync(context, _ => Task.FromException(Failure(RepositoryFailureKind.Unavailable, RepositoryWriteOutcome.PossiblyCommitted))));
        Assert.AreEqual(RepositoryWriteOutcome.PossiblyCommitted, propagated.WriteOutcome);
        Assert.IsNull(propagated.InnerException);
        Assert.AreEqual(0L, context.Response.Body.Length);
        Assert.AreEqual(1, logger.Entries.Count);
        Assert.IsNull(logger.Entries[0].Exception);
    }

    [TestMethod]
    [DataRow("io")]
    [DataRow("invalid-operation")]
    [DataRow("not-supported")]
    [DataRow("cancelled")]
    public async Task FailedErrorResponseWritePreservesRepositoryEvidenceWithoutRetry(string outputFailure)
    {
        CaptureLogger logger = new();
        ErrorHandlingMiddleware middleware = new(logger);
        using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        DefaultHttpContext context = CreateContext(services);
        using RejectingResponseBody body = new(outputFailure);
        context.Response.Body = body;
        RepositoryFailureException propagated = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() =>
            middleware.InvokeAsync(context, _ => Task.FromException(
                Failure(RepositoryFailureKind.Unavailable, RepositoryWriteOutcome.PossiblyCommitted))));
        Assert.AreEqual(RepositoryFailureKind.Unavailable, propagated.Kind);
        Assert.AreEqual(RepositoryWriteOutcome.PossiblyCommitted, propagated.WriteOutcome);
        Assert.IsNull(propagated.InnerException);
        Assert.IsFalse(propagated.Message.Contains(PrivateDetail, StringComparison.Ordinal));
        Assert.AreEqual(1, body.WriteCalls);
        Assert.AreEqual(0L, body.Length);
        Assert.AreEqual(1, logger.Entries.Count);
        Assert.IsNull(logger.Entries[0].Exception);
        Assert.IsFalse(logger.Entries[0].Message.Contains(PrivateDetail, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ExistingDomainTranslatedErrorKeepsItsStatusAndContract()
    {
        using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        DefaultHttpContext context = CreateContext(services);
        ErrorHandlingMiddleware middleware = new(new CaptureLogger());
        Niobium.ApplicationException error = new(409, "synthetic business conflict");
        await middleware.InvokeAsync(context, _ => Task.FromException(error));
        Assert.AreEqual(409, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using JsonDocument document = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.AreEqual(409, document.RootElement.GetProperty("code").GetInt32());
        Assert.AreEqual(error.Message, document.RootElement.GetProperty("message").GetString());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ActualWebApplicationUsesSharedMiddlewareForRepositoryFailure(bool http2)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0,
            listen => listen.Protocols = http2 ? HttpProtocols.Http2 : HttpProtocols.Http1));
        // Prevent the synthetic loopback host from using any externally configured exporter.
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["APPLICATIONINSIGHTS_CONNECTION_STRING"] = null,
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = null,
        });
        builder.AddPlatform();
        await using WebApplication app = builder.Build();
        app.Use(async (ctx, next) =>
        {
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.OnStarting(() =>
            {
                ctx.Response.Headers["X-Frame-Options"] = "DENY";
                return Task.CompletedTask;
            });
            await next(ctx);
        });
        app.UsePlatform();
        app.MapGet("/fixture-failure", (HttpContext ctx) =>
        {
            ctx.Response.Headers["Location"] = "/private/" + PrivateDetail;
            if (http2)
            {
                Assert.IsTrue(ctx.Response.SupportsTrailers());
                ctx.Response.DeclareTrailer("X-Stale-Receipt");
                ctx.Response.AppendTrailer("X-Stale-Receipt", PrivateDetail);
            }
            ctx.Response.OnStarting(() =>
            {
                ctx.Response.StatusCode = 201;
                ctx.Response.Headers["Location"] = "/late/" + PrivateDetail;
                ctx.Response.Headers["Set-Cookie"] = "synthetic=" + PrivateDetail;
                ctx.Response.Headers["X-Content-Type-Options"] = PrivateDetail;
                if (http2)
                {
                    ctx.Response.DeclareTrailer("X-Late-Receipt");
                    ctx.Response.AppendTrailer("X-Late-Receipt", PrivateDetail);
                }
                return Task.CompletedTask;
            });
            return Task.FromException(Failure(RepositoryFailureKind.Unavailable, RepositoryWriteOutcome.NotApplicable));
        });
        await app.StartAsync();
        try
        {
            using HttpClient client = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                BaseAddress = new Uri(app.Urls.Single()),
                DefaultRequestVersion = http2 ? HttpVersion.Version20 : HttpVersion.Version11,
                DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
            };
            using HttpResponseMessage response = await client.GetAsync("/fixture-failure");
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.IsTrue(response.Headers.CacheControl?.NoStore == true);
            Assert.IsNull(response.Headers.Location);
            Assert.IsFalse(response.Headers.Contains("Set-Cookie"));
            Assert.AreEqual("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.AreEqual("DENY", response.Headers.GetValues("X-Frame-Options").Single());
            string body = await response.Content.ReadAsStringAsync();
            Assert.AreEqual(http2 ? HttpVersion.Version20 : HttpVersion.Version11, response.Version);
            Assert.IsFalse(response.TrailingHeaders.Contains("X-Stale-Receipt"));
            Assert.IsFalse(response.TrailingHeaders.Contains("X-Late-Receipt"));
            Assert.IsFalse(response.Headers.Contains("Trailer"));
            Assert.IsFalse(body.Contains(PrivateDetail, StringComparison.Ordinal));
            using JsonDocument payload = JsonDocument.Parse(body);
            Assert.AreEqual(503, payload.RootElement.GetProperty("code").GetInt32());
        }
        finally { await app.StopAsync(); }
    }

    [TestMethod]
    public async Task ActualFunctionsAdapterWrapsOnlyHttpAndDoesNotInterceptNonHttpFailure()
    {
        CaptureLogger logger = new();
        ServiceCollection registrations = new();
        registrations.AddSingleton(new ErrorHandlingMiddleware(logger));
        using ServiceProvider services = registrations.BuildServiceProvider();
        FunctionMiddlewareAdaptor<ErrorHandlingMiddleware> adaptor = new(services);
        DefaultHttpContext http = CreateContext(services);
        FixtureFunctionContext httpFunction = new(services);
        // Matches Niobium's production FunctionContextExtensions.GetHttpContext contract.
        httpFunction.Items["HttpRequestContext"] = http;
        int calls = 0;
        RepositoryFailureException failure = Failure(RepositoryFailureKind.Unavailable, RepositoryWriteOutcome.PossiblyCommitted);
        await adaptor.Invoke(httpFunction, _ => { calls++; return Task.FromException(failure); });
        await AssertUnavailable(http);
        Assert.AreEqual(1, calls);
        Assert.AreEqual(1, logger.Entries.Count);
        FixtureFunctionContext nonHttp = new(services);
        RepositoryFailureException propagated = await Assert.ThrowsExactlyAsync<RepositoryFailureException>(() =>
            adaptor.Invoke(nonHttp, _ => { calls++; return Task.FromException(failure); }));
        // An existing worker/queue trigger still receives the original failure, not success.
        Assert.AreSame(failure, propagated);
        Assert.AreEqual(2, calls);
        Assert.AreEqual(1, logger.Entries.Count);
    }

    private static RepositoryFailureException Failure(RepositoryFailureKind kind, RepositoryWriteOutcome outcome)
        => new(kind, outcome, new InvalidOperationException(PrivateDetail));

    private static DefaultHttpContext CreateContext(IServiceProvider services)
    {
        DefaultHttpContext context = new() { RequestServices = services };
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static async Task AssertUnavailable(DefaultHttpContext context)
    {
        Assert.AreEqual(503, context.Response.StatusCode);
        Assert.AreEqual("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.AreEqual("no-cache", context.Response.Headers.Pragma.ToString());
        context.Response.Body.Position = 0;
        using JsonDocument document = await JsonDocument.ParseAsync(context.Response.Body);
        JsonElement payload = document.RootElement;
        Assert.AreEqual(503, payload.GetProperty("code").GetInt32());
        Assert.AreEqual("The service is temporarily unavailable.", payload.GetProperty("message").GetString());
        Assert.IsFalse(payload.GetRawText().Contains(PrivateDetail, StringComparison.Ordinal));
        Assert.IsFalse(payload.GetRawText().Contains("PossiblyCommitted", StringComparison.Ordinal));
    }

    private sealed class RejectingResponseBody(string outputFailure) : MemoryStream
    {
        public int WriteCalls { get; private set; }

        private Exception Refuse()
        {
            WriteCalls++;
            return outputFailure switch
            {
                "io" => new IOException(PrivateDetail),
                "invalid-operation" => new InvalidOperationException(PrivateDetail),
                "not-supported" => new NotSupportedException(PrivateDetail),
                "cancelled" => new OperationCanceledException(PrivateDetail),
                _ => throw new ArgumentOutOfRangeException(nameof(outputFailure)),
            };
        }

        public override void Write(byte[] buffer, int offset, int count) => throw Refuse();
        public override void Write(ReadOnlySpan<byte> buffer) => throw Refuse();
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.FromException(Refuse());
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromException(Refuse());
    }

    private sealed class FixtureTrailersFeature : IHttpResponseTrailersFeature
    {
        public IHeaderDictionary Trailers { get; set; } = new HeaderDictionary();
    }

    private sealed class NonSeekableBuffer : MemoryStream
    {
        public override bool CanSeek => false;
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private sealed class StartedResponseFeature : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }

    private sealed class CaptureLogger : ILogger<ErrorHandlingMiddleware>
    {
        public List<(string Message, Exception? Exception)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((formatter(state, exception), exception));
    }

    private sealed class FixtureFunctionContext(IServiceProvider services) : FunctionContext
    {
        public override string InvocationId => "synthetic-invocation";
        public override string FunctionId => "synthetic-function";
        public override TraceContext TraceContext => throw new NotSupportedException();
        public override BindingContext BindingContext => throw new NotSupportedException();
        public override Microsoft.Azure.Functions.Worker.RetryContext RetryContext => throw new NotSupportedException();
        public override IServiceProvider InstanceServices { get; set; } = services;
        public override FunctionDefinition FunctionDefinition => throw new NotSupportedException();
        public override IDictionary<object, object> Items { get; set; } = new Dictionary<object, object>();
        public override IInvocationFeatures Features => throw new NotSupportedException();
    }
}
