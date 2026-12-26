using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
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
        context.Response.StatusCode = 200;
        context.Response.ContentLength = 123;
        context.Response.Headers["Retry-After"] = "2";
        context.Response.Headers["WWW-Authenticate"] = "Bearer realm=synthetic";
        await middleware.InvokeAsync(context, _ => Task.FromException(Failure(kind, outcome)));

        await AssertUnavailable(context);
        Assert.IsFalse(context.Response.Headers.ContainsKey("Retry-After"));
        Assert.IsFalse(context.Response.Headers.ContainsKey("WWW-Authenticate"));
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
    public async Task ActualWebApplicationUsesSharedMiddlewareForRepositoryFailure()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        // Prevent the synthetic loopback host from using any externally configured exporter.
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["APPLICATIONINSIGHTS_CONNECTION_STRING"] = null,
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = null,
        });
        builder.AddPlatform();
        await using WebApplication app = builder.Build();
        app.UsePlatform();
        app.MapGet("/fixture-failure", (HttpContext _) => Task.FromException(Failure(RepositoryFailureKind.Unavailable, RepositoryWriteOutcome.NotApplicable)));
        await app.StartAsync();
        try
        {
            using HttpClient client = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            { BaseAddress = new Uri(app.Urls.Single()) };
            using HttpResponseMessage response = await client.GetAsync("/fixture-failure");
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.IsTrue(response.Headers.CacheControl?.NoStore == true);
            string body = await response.Content.ReadAsStringAsync();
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
        public override RetryContext RetryContext => throw new NotSupportedException();
        public override IServiceProvider InstanceServices { get; set; } = services;
        public override FunctionDefinition FunctionDefinition => throw new NotSupportedException();
        public override IDictionary<object, object> Items { get; set; } = new Dictionary<object, object>();
        public override IInvocationFeatures Features => throw new NotSupportedException();
    }
}
