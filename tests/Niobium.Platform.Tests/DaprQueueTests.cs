using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Niobium.Messaging;
using Niobium.Messaging.Dapr;

namespace Niobium.Platform.Tests
{
    [TestClass]
    public sealed class DaprQueueTests
    {
        private sealed record DispatchPostCommand(Guid JobId, string Text);
        private sealed record Routed<T>(T Value);
        private static readonly DispatchPostCommand Example = new(Guid.NewGuid(), "Synthetic\nqueue 🌿");
        private static readonly DaprQueue<DispatchPostCommand> Publisher = new("edge-bus");
        private static readonly DaprQueue<DispatchPostCommand> Receiver = new("dispatcher-bus");

        private static WebApplication Host()
        {
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            return builder.Build();
        }

        private static JsonObject Envelope() => new()
        {
            ["specversion"] = "1.0",
            ["id"] = Guid.NewGuid().ToString(),
            ["source"] = "edge",
            ["type"] = "com.dapr.event.sent",
            ["pubsubname"] = "edge-bus",
            ["topic"] = "dispatchpostcommand",
            ["datacontenttype"] = "application/json; charset=utf-8",
            ["traceparent"] = "synthetic",
            ["data"] = JsonSerializer.SerializeToNode(Example, JsonSerializerOptions.Web)
        };

        [TestMethod]
        public void RouteNamesFollowTheContractUnlessExplicitlyConfigured()
        {
            Assert.AreEqual("dispatchpostcommand", Publisher.Name);
            Assert.AreEqual("routed-dispatchpostcommand", new DaprQueue<Routed<DispatchPostCommand>>("a").Name);
            Assert.AreEqual("audit.v2", new DaprQueue<DispatchPostCommand>("audit", "audit.v2").Name);
            Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddDaprQueuePublisher(Publisher, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddDaprQueuePublisher(Publisher, 65536));
            Assert.Throws<ArgumentException>(() => new ServiceCollection().AddDaprQueuePublisher(new DaprQueue<DispatchPostCommand>("bulk")));
        }

        [TestMethod]
        [DataRow("")]
        [DataRow("..")]
        [DataRow("../other")]
        [DataRow("bus#fragment")]
        [DataRow("bus?metadata.rawPayload=true")]
        [DataRow("bus%2fother")]
        [DataRow(" a ")]
        public void RejectsNonliteralPathSegments(string invalid)
        {
            Assert.Throws<ArgumentException>(() => new DaprQueue<DispatchPostCommand>(invalid));
            Assert.Throws<ArgumentException>(() => new DaprQueue<DispatchPostCommand>("bus", invalid));
        }

        [TestMethod]
        [DataRow(204)]
        [DataRow(200)]
        [DataRow(307)]
        [DataRow(503)]
        public async Task PublisherPostsTheCommandOnceAndRequiresNoContent(int status)
        {
            await using WebApplication sidecar = Host();
            int requests = 0;
            string? body = null;
            string? contentType = null;
            sidecar.MapPost("/v1.0/publish/edge-bus/dispatchpostcommand", async (HttpContext ctx) =>
            {
                Interlocked.Increment(ref requests);
                contentType = ctx.Request.ContentType;
                using StreamReader reader = new(ctx.Request.Body);
                body = await reader.ReadToEndAsync();
                ctx.Response.StatusCode = status;
                ctx.Response.Headers.Location = "/redirected";
            });
            sidecar.MapPost("/redirected", () =>
            {
                Interlocked.Increment(ref requests);
                return Results.NoContent();
            });
            await sidecar.StartAsync();
            ServiceCollection services = new();
            services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
            services.AddDaprQueuePublisher(Publisher, new Uri(sidecar.Urls.Single()).Port);
            await using ServiceProvider provider = services.BuildServiceProvider();
            var client = provider.GetRequiredService<IMessagePublisher<DispatchPostCommand>>();
            Assert.AreSame<object>(client, provider.GetRequiredService<IDaprQueuePublisher<DispatchPostCommand>>());
            if (status == 204)
            {
                await client.PublishAsync(Example);
            }
            else
            {
                HttpRequestException error = await Assert.ThrowsExactlyAsync<HttpRequestException>(
                    () => client.PublishAsync(Example));
                Assert.AreEqual((HttpStatusCode)status, error.StatusCode);
            }

            Assert.AreEqual(1, requests);
            Assert.IsTrue(contentType?.StartsWith("application/json", StringComparison.Ordinal) == true);
            Assert.IsNotNull(body);
            Assert.IsTrue(JsonNode.DeepEquals(Envelope()["data"], JsonNode.Parse(body)));
            await Assert.ThrowsAsync<OperationCanceledException>(
                () => client.PublishAsync(Example, new CancellationToken(true)));
            Assert.AreEqual(1, requests);
        }

        [TestMethod]
        public async Task LostResponseDoesNotRepeatAnAcceptedRequest()
        {
            await using WebApplication sidecar = Host();
            int calls = 0;
            sidecar.MapPost("/v1.0/publish/edge-bus/archive", async context =>
            {
                await context.Request.Body.CopyToAsync(Stream.Null);
                Interlocked.Increment(ref calls);
                context.Abort();
            });
            await sidecar.StartAsync();
            ServiceCollection services = new();
            services.AddDaprQueuePublisher(new DaprQueue<DispatchPostCommand>("edge-bus", "archive"),
                new Uri(sidecar.Urls.Single()).Port);
            services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
            await using ServiceProvider provider = services.BuildServiceProvider();
            var client = provider.GetRequiredService<IDaprQueuePublisher<DispatchPostCommand>>();
            await Assert.ThrowsAsync<HttpRequestException>(() => client.PublishAsync(Example));
            Assert.AreEqual(1, calls);
        }

        [TestMethod]
        public async Task RejectsNonObjectContractBeforeConnecting()
        {
            ServiceCollection services = new();
            services.AddDaprQueuePublisher(new DaprQueue<string>("test"), 1);
            await using ServiceProvider provider = services.BuildServiceProvider();
            var client = provider.GetRequiredService<IDaprQueuePublisher<string>>();
            await Assert.ThrowsAsync<ArgumentException>(() => client.PublishAsync("raw text"));
        }

        private sealed class Handler(Func<DispatchPostCommand, CancellationToken, Task> handle)
            : IMessageHandler<DispatchPostCommand>, IDaprQueueHandler<DispatchPostCommand>
        {
            public Task HandleAsync(DispatchPostCommand message, CancellationToken token) => handle(message, token);
        }

        private static WebApplication Subscriber(Handler handler, bool remote = false, bool useLegacy = false)
        {
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            if (useLegacy)
                builder.Services.AddScoped<IDaprQueueHandler<DispatchPostCommand>>(_ => handler);
            else
                builder.Services.AddScoped<IMessageHandler<DispatchPostCommand>>(_ => handler);
            WebApplication app = builder.Build();
            if (remote)
            {
                app.Use(async (context, next) =>
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
                    await next(context);
                });
            }

            app.MapDaprQueue(Receiver, "edge", Publisher.Component);
            return app;
        }

        [TestMethod]
        public async Task LegacyHandlerRemainsUsableDuringAdoption()
        {
            int calls = 0;
            await using WebApplication app = Subscriber(new Handler((_, _) =>
            {
                Interlocked.Increment(ref calls);
                return Task.CompletedTask;
            }), useLegacy: true);
            await app.StartAsync();
            using HttpClient client = new() { BaseAddress = new Uri(app.Urls.Single()) };
            Assert.AreEqual("""{"status":"SUCCESS"}""", await Decision(client, Envelope().ToJsonString()));
            Assert.AreEqual(1, calls);
        }

        private static async Task<string> Decision(HttpClient client, string json)
        {
            using StringContent content = new(json, Encoding.UTF8, "application/cloudevents+json");
            using HttpResponseMessage response = await client.PostAsync("/dapr/receive", content);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync();
        }

        [TestMethod]
        public async Task SubscriptionUsesLocalComponentAndWaitsForSuccessfulHandler()
        {
            TaskCompletionSource<DispatchPostCommand> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await using WebApplication app = Subscriber(new Handler((command, token) =>
            {
                entered.SetResult(command);
                return finish.Task.WaitAsync(token);
            }));
            await app.StartAsync();
            using HttpClient client = new() { BaseAddress = new Uri(app.Urls.Single()) };
            JsonElement subscriptions = await client.GetFromJsonAsync<JsonElement>("/dapr/subscribe");
            Assert.AreEqual(1, subscriptions.GetArrayLength());
            Assert.AreEqual(Receiver.Component, subscriptions[0].GetProperty("pubsubname").GetString());
            Assert.AreEqual("dispatchpostcommand", subscriptions[0].GetProperty("topic").GetString());
            Assert.AreEqual("/dapr/receive", subscriptions[0].GetProperty("route").GetString());
            Task<string> response = Decision(client, Envelope().ToJsonString());
            try
            {
                Assert.AreEqual(Example, await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.IsFalse(response.IsCompleted);
            }
            finally
            {
                finish.TrySetResult();
            }
            Assert.AreEqual("""{"status":"SUCCESS"}""", await response);
        }

        [TestMethod]
        public async Task NonJsonAndOversizedRequestsNeverReachTheHandler()
        {
            int called = 0;
            await using WebApplication app = Subscriber(new Handler((_, _) =>
            {
                Interlocked.Increment(ref called);
                return Task.CompletedTask;
            }));
            await app.StartAsync();
            using HttpClient client = new() { BaseAddress = new Uri(app.Urls.Single()) };
            using StringContent text = new(Envelope().ToJsonString());
            using HttpResponseMessage response = await client.PostAsync("/dapr/receive", text);
            Assert.AreEqual("""{"status":"RETRY"}""", await response.Content.ReadAsStringAsync());
            JsonObject large = Envelope();
            large["extra"] = new string('a', 256 * 1024);
            using StringContent content = new(large.ToJsonString(), Encoding.UTF8, "application/cloudevents+json");
            using HttpResponseMessage tooLarge = await client.PostAsync("/dapr/receive", content);
            string answer = await tooLarge.Content.ReadAsStringAsync();
            Assert.IsTrue(tooLarge.StatusCode == HttpStatusCode.RequestEntityTooLarge || answer == """{"status":"RETRY"}""");
            Assert.AreEqual(0, called);
        }

        [TestMethod]
        public async Task InvalidEnvelopeOrPayloadNeverInvokesHandler()
        {
            int called = 0;
            await using WebApplication app = Subscriber(new Handler((_, _) =>
            {
                Interlocked.Increment(ref called);
                return Task.CompletedTask;
            }));
            await app.StartAsync();
            using HttpClient client = new() { BaseAddress = new Uri(app.Urls.Single()) };
            List<string> invalid = ["{", "null", "[]", "{}", Envelope().ToJsonString().Replace("\"id\":", "\"id\":\"first\",\"id\":")];
            foreach (string field in new[] { "specversion", "source", "type", "topic", "pubsubname", "id" })
            {
                JsonObject message = Envelope();
                message[field] = field == "id" ? " " : "unexpected";
                invalid.Add(message.ToJsonString());
                message.Remove(field);
                invalid.Add(message.ToJsonString());
            }
            JsonObject binary = Envelope();
            binary["data_base64"] = "AA==";
            invalid.Add(binary.ToJsonString());
            JsonObject otherType = Envelope();
            otherType["datacontenttype"] = "text/plain";
            invalid.Add(otherType.ToJsonString());
            foreach (string data in new[] { "null", "[]", "{}", """{"text":"missing id"}""", """{"jobId":42,"text":null}""" })
            {
                JsonObject message = Envelope();
                message["data"] = JsonNode.Parse(data);
                invalid.Add(message.ToJsonString());
            }
            foreach (string body in invalid)
            {
                Assert.AreEqual("""{"status":"RETRY"}""", await Decision(client, body));
            }
            Assert.AreEqual(0, called);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task HandlerFailureOrCancellationDoesNotSucceed(bool cancelled)
        {
            await using WebApplication app = Subscriber(new Handler((_, _) => cancelled
                ? Task.FromCanceled(new CancellationToken(true))
                : Task.FromException(new InvalidOperationException("private provider error"))));
            await app.StartAsync();
            using HttpClient client = new() { BaseAddress = new Uri(app.Urls.Single()) };
            Assert.AreEqual("""{"status":"RETRY"}""", await Decision(client, Envelope().ToJsonString()));
        }

        [TestMethod]
        public async Task ExternalRequestsCannotDiscoverOrInvokeSubscription()
        {
            int calls = 0;
            await using WebApplication app = Subscriber(new Handler((_, _) =>
            {
                Interlocked.Increment(ref calls);
                return Task.CompletedTask;
            }), remote: true);
            await app.StartAsync();
            using HttpClient client = new() { BaseAddress = new Uri(app.Urls.Single()) };
            using HttpResponseMessage discovery = await client.GetAsync("/dapr/subscribe");
            using HttpResponseMessage callback = await client.PostAsJsonAsync("/dapr/receive", Envelope());
            Assert.AreEqual(HttpStatusCode.Forbidden, discovery.StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, callback.StatusCode);
            Assert.AreEqual(0, calls);
        }
    }
}
