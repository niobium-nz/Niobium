using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Niobium.Messaging;
using Niobium.Messaging.Dapr;

namespace Niobium.Platform.Tests
{
    [TestClass]
    public sealed class DaprPublisherSourceTests
    {
        private sealed record DispatchPostCommand(Guid JobId, string Text);
        private static readonly DispatchPostCommand Example = new(Guid.NewGuid(), "Synthetic");
        private static readonly DaprQueue<DispatchPostCommand> Queue = new("receiver");
        private static readonly DaprPublisherSource Edge = new("edge", "edge-bus");
        private static readonly DaprPublisherSource Recovery = new("recovery", "recovery-bus");

        private sealed class Handler : IMessageHandler<DispatchPostCommand>
        {
            public int Calls;
            public bool Fail;
            public CancellationTokenSource? CancelAfterHandler;
            public Task HandleAsync(DispatchPostCommand message, CancellationToken cancellationToken)
            {
                Assert.AreEqual(Example, message);
                Calls++;
                if (Fail) throw new IOException("Synthetic private error");
                CancelAfterHandler?.Cancel();
                return Task.CompletedTask;
            }
        }

        private static WebApplication Application(Handler handler)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.Services.AddScoped<IMessageHandler<DispatchPostCommand>>(_ => handler);
            return builder.Build();
        }

        private static JsonObject Envelope(DaprPublisherSource source) => new()
        {
            ["specversion"] = "1.0", ["type"] = "com.dapr.event.sent", ["id"] = "synthetic",
            ["source"] = source.AppId, ["pubsubname"] = source.Component, ["topic"] = Queue.Name,
            ["datacontenttype"] = "application/json",
            ["data"] = JsonSerializer.SerializeToNode(Example, JsonSerializerOptions.Web)
        };

        // Invoke the actual mapped ASP.NET endpoint with a synthetic HttpContext. No listener,
        // network, sidecar, credentials, broker or publisher client is used by these tests.
        private static async Task<(int Status, string Body)> Invoke(WebApplication app,
            string path, string json = "", bool remote = false, CancellationToken token = default)
        {
            RouteEndpoint endpoint = ((IEndpointRouteBuilder)app).DataSources
                .SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
                .Single(route => route.RoutePattern.RawText == path);
            await using var scope = app.Services.CreateAsyncScope();
            var context = new DefaultHttpContext
            {
                RequestServices = scope.ServiceProvider, RequestAborted = token
            };
            context.Connection.RemoteIpAddress = remote ? IPAddress.Parse("192.0.2.1") : IPAddress.Loopback;
            context.Request.Method = path == "/dapr/receive" ? "POST" : "GET";
            context.Request.Path = path;
            context.Request.ContentType = "application/cloudevents+json";
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(json));
            context.Response.Body = new MemoryStream();
            await endpoint.RequestDelegate!(context);
            return (context.Response.StatusCode, Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray()));
        }

        private static async Task<string> Decision(WebApplication app, JsonObject envelope)
        {
            var result = await Invoke(app, "/dapr/receive", envelope.ToJsonString());
            Assert.AreEqual(200, result.Status);
            return JsonNode.Parse(result.Body)!["status"]!.GetValue<string>();
        }

        [TestMethod]
        public async Task ExplicitPairsOnlyAndConfigurationIsFrozenAtRegistration()
        {
            Handler handler = new();
            await using var app = Application(handler);
            List<DaprPublisherSource> selected = [Edge, Recovery];
            app.MapDaprQueue(Queue, selected);
            selected.Clear();
            selected.Add(new("hijack", "hijack-bus"));

            Assert.AreEqual("SUCCESS", await Decision(app, Envelope(Edge)));
            Assert.AreEqual("SUCCESS", await Decision(app, Envelope(Recovery)));
            foreach (DaprPublisherSource invalid in new[] {
                new DaprPublisherSource(Edge.AppId, Recovery.Component), new(Recovery.AppId, Edge.Component),
                new("hijack", "hijack-bus"), new("Edge", Edge.Component), new(Edge.AppId, "Edge-bus")
            })
                Assert.AreEqual("RETRY", await Decision(app, Envelope(invalid)));
            Assert.AreEqual(2, handler.Calls);

            var discovery = await Invoke(app, "/dapr/subscribe");
            JsonArray subscriptions = JsonNode.Parse(discovery.Body)!.AsArray();
            Assert.HasCount(1, subscriptions);
            Assert.AreEqual("receiver", subscriptions[0]!["pubsubname"]!.GetValue<string>());
            Assert.AreEqual(Queue.Name, subscriptions[0]!["topic"]!.GetValue<string>());
        }

        [TestMethod]
        public async Task LegacySinglePairAndExistingFailureGuardsRetained()
        {
            Handler handler = new();
            await using var app = Application(handler);
            app.MapDaprQueue(Queue, Edge.AppId, Edge.Component);
            Assert.AreEqual("SUCCESS", await Decision(app, Envelope(Edge)));
            Assert.AreEqual("RETRY", await Decision(app, Envelope(Recovery)));
            var malformed = Envelope(Edge);
            malformed["data"] = "not-an-object";
            Assert.AreEqual("RETRY", await Decision(app, malformed));
            var wrongTopic = Envelope(Edge);
            wrongTopic["topic"] = "unrelated";
            Assert.AreEqual("RETRY", await Decision(app, wrongTopic));
            var duplicate = Envelope(Edge).ToJsonString().Insert(1, "\"source\":\"edge\",");
            Assert.AreEqual("RETRY", JsonNode.Parse((await Invoke(app, "/dapr/receive", duplicate)).Body)!["status"]!.GetValue<string>());
            Assert.AreEqual(403, (await Invoke(app, "/dapr/receive", Envelope(Edge).ToJsonString(), remote: true)).Status);
            Assert.AreEqual(403, (await Invoke(app, "/dapr/subscribe", remote: true)).Status);
            Assert.AreEqual(1, handler.Calls);
            handler.Fail = true;
            var failure = await Invoke(app, "/dapr/receive", Envelope(Edge).ToJsonString());
            Assert.AreEqual("RETRY", JsonNode.Parse(failure.Body)!["status"]!.GetValue<string>());
            Assert.IsFalse(failure.Body.Contains("Synthetic private error", StringComparison.Ordinal));
        }

        [TestMethod]
        public async Task AdmittedRecoverySourceStillRequiresSuccessfulUncancelledHandler()
        {
            Handler handler = new() { Fail = true };
            await using var app = Application(handler);
            app.MapDaprQueue(Queue, [Edge, Recovery]);
            Assert.AreEqual("RETRY", await Decision(app, Envelope(Recovery)));
            Assert.AreEqual(1, handler.Calls);

            // To avoid asking the real HTTP response writer to write on a cancelled token,
            // verify pre-cancellation through a request whose token is already cancelled.
            handler.Fail = false;
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            // Cancellation may abort response writing; it must never return SUCCESS or invoke the handler.
            try
            {
                var result = await Invoke(app, "/dapr/receive", Envelope(Recovery).ToJsonString(), token: cancellation.Token);
                Assert.IsFalse(result.Body.Contains("SUCCESS", StringComparison.Ordinal));
            }
            catch (OperationCanceledException) { }
            Assert.AreEqual(1, handler.Calls);

            using var during = new CancellationTokenSource();
            handler.CancelAfterHandler = during;
            try
            {
                var result = await Invoke(app, "/dapr/receive", Envelope(Recovery).ToJsonString(), token: during.Token);
                Assert.IsFalse(result.Body.Contains("SUCCESS", StringComparison.Ordinal));
            }
            catch (OperationCanceledException) { }
            Assert.AreEqual(2, handler.Calls);
        }

        [TestMethod]
        public async Task InvalidAllowlistFailsAtRegistrationBeforeAnyRoute()
        {
            foreach (IReadOnlyList<DaprPublisherSource> invalid in new IReadOnlyList<DaprPublisherSource>[]
            {
                [], [Edge, Edge], [new("*", "edge-bus")], [new("edge", "*")], [null!],
                Enumerable.Range(0, 17).Select(i => new DaprPublisherSource("edge" + i, "bus")).ToArray()
            })
            {
                await using var app = Application(new Handler());
                Assert.Throws<ArgumentException>(() => app.MapDaprQueue(Queue, invalid));
                Assert.IsEmpty(((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints));
            }
        }
    }
}
