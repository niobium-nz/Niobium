using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Niobium.WhatsApp.Waha;
using Niobium.SNS;

namespace Niobium.Platform.Tests
{
    [TestClass]
    public sealed class WahaClientTests
    {
        private const string ReaderKey = "synthetic-reader-key";
        private const string SenderKey = "synthetic-sender-key";
        private const string Group = "1000-11@g.us";
        private static readonly byte[] Png = [137, 80, 78, 71, 13, 10, 26, 10, 1];
        private static readonly byte[] Jpeg = [255, 216, 255, 1];

        private sealed class Log : ILoggerProvider, ILogger
        {
            public ConcurrentBag<string> Lines { get; } = [];
            public ILogger CreateLogger(string categoryName) => this;
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Dispose() { }

            void ILogger.Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
                Func<TState, Exception?, string> format) => Lines.Add(format(state, exception));
        }

        private static WebApplication Host()
        {
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            return builder.Build();
        }

        private static int Port(WebApplication host) => new Uri(host.Urls.Single()).Port;

        private static ServiceProvider Clients(WebApplication host, Log? log = null)
        {
            ServiceCollection services = new();
            services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
            services.AddWahaReader(ReaderKey, Port(host));
            services.AddWahaSender(SenderKey, Port(host));
            if (log is not null)
            {
                services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(log));
            }

            return services.BuildServiceProvider();
        }

        [TestMethod]
        public async Task RolesHaveSeparatePortsAndKeysAndDoNotExposeEachOthersOperations()
        {
            await using WebApplication reader = Host();
            await using WebApplication sender = Host();
            reader.MapGet("/api/sessions/default", (HttpContext c) => Results.Json(new
            {
                name = "default", status = c.Request.Headers["X-Api-Key"] == ReaderKey ? "WORKING" : "FAILED"
            }));
            sender.MapGet("/api/sessions/default", (HttpContext c) => Results.Json(new
            {
                name = "default", status = c.Request.Headers["X-Api-Key"] == SenderKey ? "STOPPED" : "FAILED"
            }));
            await reader.StartAsync();
            await sender.StartAsync();
            ServiceCollection services = new();
            services.AddWahaReader(ReaderKey, Port(reader)).AddWahaSender(SenderKey, Port(sender));
            await using ServiceProvider provider = services.BuildServiceProvider();
            IWahaReader input = provider.GetRequiredService<IWahaReader>();
            IWahaSender output = provider.GetRequiredService<IWahaSender>();
            Assert.IsFalse(input is IWahaSender);
            Assert.IsFalse(output is IWahaReader);
            Assert.AreEqual(WahaSessionState.Working, await input.GetStatusAsync());
            Assert.AreEqual(WahaSessionState.Stopped, await output.GetStatusAsync());
            Assert.Throws<InvalidOperationException>(() => services.AddWahaSender("other"));
            Assert.Throws<ArgumentException>(() => new ServiceCollection().AddWahaSender("key\nvalue"));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddWahaReader(ReaderKey, 0));
        }

        [TestMethod]
        [DataRow("start", false)]
        [DataRow("stop", false)]
        [DataRow("start", true)]
        [DataRow("stop", true)]
        public async Task LostTransitionResponseDoesNotRepeatTheWireRequest(string operation, bool sender)
        {
            // Count actual HTTP requests below any delegating handlers. Close cleanly
            // after receiving each empty POST, before sending a single response byte.
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            ServiceCollection services = new();
            services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
            if (sender)
            {
                services.ConfigureHttpClientDefaults(http =>
                    http.ConfigureHttpClient(client => client.DefaultRequestHeaders.ExpectContinue = true));
            }
            services.AddWahaReader(ReaderKey, port).AddWahaSender(SenderKey, port);
            await using ServiceProvider provider = services.BuildServiceProvider();
            IWahaSession client = sender ? provider.GetRequiredService<IWahaSender>() : provider.GetRequiredService<IWahaReader>();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var done = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            List<(string Path, bool Empty, bool Expect)> requests = [];

            async Task ReceiveAsync()
            {
                while (!done.IsCancellationRequested)
                {
                    using TcpClient peer = await listener.AcceptTcpClientAsync(done.Token);
                    using var input = new StreamReader(peer.GetStream(), Encoding.ASCII);
                    string? line = await input.ReadLineAsync(done.Token);
                    Assert.IsNotNull(line);
                    bool empty = false;
                    bool expect = false;
                    while (await input.ReadLineAsync(done.Token) is { Length: > 0 } header)
                    {
                        empty |= header.Equals("Content-Length: 0", StringComparison.OrdinalIgnoreCase);
                        expect |= header.StartsWith("Expect:", StringComparison.OrdinalIgnoreCase);
                    }
                    requests.Add((line, empty, expect));
                }
            }

            Task receive = ReceiveAsync();
            try
            {
                await Assert.ThrowsExactlyAsync<WahaException>(() =>
                    operation == "start" ? client.StartAsync(deadline.Token) : client.StopAsync(deadline.Token));
            }
            finally
            {
                await done.CancelAsync();
                try { await receive; }
                catch (OperationCanceledException) when (!deadline.IsCancellationRequested) { }
            }
            Assert.HasCount(1, requests);
            Assert.AreEqual(($"POST /api/sessions/default/{operation} HTTP/1.1", true, false), requests.Single());
        }

        [TestMethod]
        public async Task LifecycleIsExplicitAndChecksTheEngineAndSession()
        {
            await using WebApplication host = Host();
            List<string> actions = [];
            string engine = "NOWEB";
            host.MapGet("/api/server/version", () => Results.Json(new { version = "2026.11.1", engine }));
            host.MapPost("/api/sessions", (JsonElement body) =>
            {
                actions.Add("create");
                Assert.AreEqual("default", body.GetProperty("name").GetString());
                Assert.IsFalse(body.GetProperty("start").GetBoolean());
                Assert.IsFalse(body.GetProperty("config").GetProperty("noweb").GetProperty("store").GetProperty("enabled").GetBoolean());
                return Results.Json(new { name = "default", status = "STOPPED" }, statusCode: 201);
            });
            host.MapPost("/api/sessions/default/{operation}", (string operation) =>
            {
                actions.Add(operation);
                return Results.NoContent();
            });
            await host.StartAsync();
            await using ServiceProvider provider = Clients(host);
            IWahaReader reader = provider.GetRequiredService<IWahaReader>();
            await reader.VerifyRuntimeAsync();
            Assert.AreEqual(WahaSessionState.Missing, await reader.GetStatusAsync());
            Assert.IsEmpty(actions);
            await reader.CreateStoppedAsync();
            await reader.StartAsync();
            await reader.StopAsync();
            CollectionAssert.AreEqual(new[] { "create", "start", "stop" }, actions);
            engine = "WEBJS";
            await Assert.ThrowsExactlyAsync<WahaException>(() => reader.VerifyRuntimeAsync());
        }

        [TestMethod]
        public async Task QrNeedsTheMatchingStateAndPngResponse()
        {
            await using WebApplication host = Host();
            int qrReads = 0;
            string status = "STARTING";
            string session = "default";
            host.MapGet("/api/sessions/default", () => Results.Json(new { name = session, status }));
            host.MapGet("/api/default/auth/qr", (HttpContext ctx) =>
            {
                Assert.AreEqual("image/png", ctx.Request.Headers.Accept.ToString());
                qrReads++;
                return Results.Bytes(qrReads == 1 ? Png : Jpeg, "image/png");
            });
            await host.StartAsync();
            Log log = new();
            await using ServiceProvider provider = Clients(host, log);
            IWahaSender sender = provider.GetRequiredService<IWahaSender>();
            await Assert.ThrowsExactlyAsync<WahaException>(() => sender.GetQrPngAsync());
            Assert.AreEqual(0, qrReads);
            status = "SCAN_QR_CODE";
            CollectionAssert.AreEqual(Png, await sender.GetQrPngAsync());
            await Assert.ThrowsExactlyAsync<WahaException>(() => sender.GetQrPngAsync());
            session = "unexpected";
            await Assert.ThrowsExactlyAsync<WahaException>(() => sender.GetStatusAsync());
            Assert.IsFalse(log.Lines.Any(l => l.Contains(SenderKey) || l.Contains(Convert.ToBase64String(Png))
                || l.Contains("/auth/qr")));
        }

        [TestMethod]
        public async Task SendsNativeTextAndInlineCaptionedImagesWithMatchingReceipts()
        {
            await using WebApplication host = Host();
            List<(string Path, JsonElement Body)> sent = [];
            host.MapPost("/api/{operation}", (string operation, JsonElement body, HttpContext ctx) =>
            {
                Assert.AreEqual(SenderKey, ctx.Request.Headers["X-Api-Key"].ToString());
                sent.Add((operation, body.Clone()));
                return Results.Json(new { key = new { remoteJid = Group, fromMe = true, id = "accepted" } }, statusCode: 201);
            });
            await host.StartAsync();
            Log log = new();
            await using ServiceProvider provider = Clients(host, log);
            IWahaSender sender = provider.GetRequiredService<IWahaSender>();
            const string text = "private synthetic\n🌿";
            await sender.SendTextAsync(Group, text);
            await sender.SendImageAsync(Group, new WahaImage("image/png", Png), text);
            await sender.SendImageAsync(Group, new WahaImage("image/jpeg", Jpeg), "");
            Assert.AreEqual(3, sent.Count);
            foreach ((_, JsonElement body) in sent)
            {
                Assert.AreEqual("default", body.GetProperty("session").GetString());
                Assert.AreEqual(Group, body.GetProperty("chatId").GetString());
            }
            Assert.AreEqual("sendText", sent[0].Path);
            Assert.AreEqual(text, sent[0].Body.GetProperty("text").GetString());
            Assert.IsFalse(sent[0].Body.GetProperty("linkPreview").GetBoolean());
            Assert.AreEqual("sendImage", sent[1].Path);
            Assert.AreEqual(text, sent[1].Body.GetProperty("caption").GetString());
            JsonElement file = sent[1].Body.GetProperty("file");
            Assert.AreEqual("image/png", file.GetProperty("mimetype").GetString());
            Assert.AreEqual("image.png", file.GetProperty("filename").GetString());
            CollectionAssert.AreEqual(Png, file.GetProperty("data").GetBytesFromBase64());
            Assert.AreEqual("image/jpeg", sent[2].Body.GetProperty("file").GetProperty("mimetype").GetString());
            Assert.IsFalse(log.Lines.Any(l => l.Contains(SenderKey) || l.Contains(Group) || l.Contains("private synthetic")));
        }

        [TestMethod]
        [DataRow(307)]
        [DataRow(503)]
        [DataRow(200)]
        [DataRow(204)]
        public async Task UncertainSendFailsWithoutRedirectOrRetry(int status)
        {
            await using WebApplication host = Host();
            int calls = 0;
            host.MapPost("/api/sendText", (HttpContext ctx) =>
            {
                Interlocked.Increment(ref calls);
                ctx.Response.Headers.Location = "/other";
                return status == 204 ? Results.NoContent() : Results.Json(new
                {
                    key = new { id = "private-error", remoteJid = "222@g.us", fromMe = true }
                }, statusCode: status);
            });
            host.MapPost("/other", () => Interlocked.Increment(ref calls));
            await host.StartAsync();
            await using ServiceProvider provider = Clients(host);
            IWahaSender sender = provider.GetRequiredService<IWahaSender>();
            WahaException error = await Assert.ThrowsExactlyAsync<WahaException>(() => sender.SendTextAsync(Group, "sample"));
            Assert.AreEqual(1, calls);
            Assert.DoesNotContain("private-error", error.ToString());
            await Assert.ThrowsAsync<ArgumentException>(() => sender.SendTextAsync("direct@c.us", "hidden"));
            await Assert.ThrowsAsync<ArgumentException>(() => sender.SendTextAsync(Group, " "));
            Assert.Throws<ArgumentException>(() => new WahaImage("image/png", Jpeg));
            Assert.AreEqual(1, calls);
        }

        [TestMethod]
        [DataRow(404, WahaSessionState.Missing)]
        [DataRow(503, WahaSessionState.Unavailable)]
        public async Task MissingAndTemporarilyUnavailableStayDistinct(int status, WahaSessionState expected)
        {
            await using WebApplication host = Host();
            host.MapGet("/api/sessions/default", () => Results.StatusCode(status));
            await host.StartAsync();
            await using ServiceProvider provider = Clients(host);
            Assert.AreEqual(expected, await provider.GetRequiredService<IWahaReader>().GetStatusAsync());
        }

        [TestMethod]
        [DataRow("null")]
        [DataRow("{")]
        [DataRow("""{"name":"default","status":"INVALID"}""")]
        [DataRow("""{"name":"default","status":"FAILED","status":"WORKING"}""")]
        public async Task InvalidSessionResponseCannotReportWorking(string body)
        {
            await using WebApplication host = Host();
            host.MapGet("/api/sessions/default", () => Results.Text(body, "application/json"));
            await host.StartAsync();
            await using ServiceProvider provider = Clients(host);
            IWahaSender sender = provider.GetRequiredService<IWahaSender>();
            await Assert.ThrowsExactlyAsync<WahaException>(() => sender.GetStatusAsync());
        }

        [TestMethod]
        public async Task OversizedQrAndMismatchedFileTypeAreRejected()
        {
            await using WebApplication host = Host();
            host.MapGet("/api/sessions/default", () => Results.Json(new { name = "default", status = "SCAN_QR_CODE" }));
            host.MapGet("/api/default/auth/qr", () => Results.Bytes(new byte[300_000], "image/png"));
            host.MapGet("/api/files/default/test.jpg", () => Results.Bytes(Png, "image/png"));
            await host.StartAsync();
            await using ServiceProvider provider = Clients(host);
            IWahaReader reader = provider.GetRequiredService<IWahaReader>();
            await Assert.ThrowsExactlyAsync<WahaException>(() => reader.GetQrPngAsync());
            WahaMessage? photo = Parse(reader, Incoming(Port(host)));
            Assert.IsNotNull(photo);
            await Assert.ThrowsExactlyAsync<WahaException>(() => reader.DownloadImageAsync(photo));
        }

        [TestMethod]
        public async Task LostProviderResponseRemainsUnconfirmed()
        {
            await using WebApplication host = Host();
            int calls = 0;
            host.MapPost("/api/sendImage", async context =>
            {
                await context.Request.Body.CopyToAsync(Stream.Null);
                Interlocked.Increment(ref calls);
                context.Abort();
            });
            await host.StartAsync();
            await using ServiceProvider provider = Clients(host);
            IWahaSender sender = provider.GetRequiredService<IWahaSender>();
            WahaImage image = new("image/jpeg", Jpeg);
            await Assert.ThrowsExactlyAsync<WahaException>(() => sender.SendImageAsync(Group, image, "caption"));
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                sender.SendImageAsync(Group, image, "caption", new CancellationToken(true)));
            Assert.AreEqual(1, calls);
        }

        private static JsonObject Incoming(int port) => new()
        {
            ["event"] = "message", ["session"] = "default",
            ["payload"] = new JsonObject
            {
                ["id"] = "message-id", ["from"] = Group, ["fromMe"] = false, ["body"] = "caption",
                ["timestamp"] = 1700000000, ["hasMedia"] = true,
                ["media"] = new JsonObject
                {
                    ["mimetype"] = "image/jpeg", ["url"] = $"http://localhost:{port}/api/files/default/test.jpg"
                },
                ["_data"] = new JsonObject
                {
                    ["key"] = new JsonObject { ["remoteJid"] = Group, ["fromMe"] = false, ["id"] = "test" },
                    ["message"] = new JsonObject
                    {
                        ["imageMessage"] = new JsonObject { ["mimetype"] = "image/jpeg", ["caption"] = "caption" }
                    }
                }
            }
        };

        private static WahaMessage? Parse(IWahaReader reader, JsonObject envelope) =>
            reader.ReadMessage(Encoding.UTF8.GetBytes(envelope.ToJsonString()), Group);

        [TestMethod]
        public async Task NeutralInboundMapsOnlyTheExpectedSourceAndOriginalMedia()
        {
            await using WebApplication host = Host();
            host.MapGet("/api/files/default/test.jpg", () => Results.Bytes(Jpeg, "image/jpeg"));
            await host.StartAsync();
            await using ServiceProvider provider = new ServiceCollection().AddWahaSocialReader(ReaderKey, Port(host)).BuildServiceProvider();
            ISocialInboundReader reader = provider.GetRequiredService<ISocialInboundReader>();
            Assert.AreEqual(SocialFeatures.InboundEvent | SocialFeatures.MediaDownload, reader.Features);
            Assert.IsNull(provider.GetService<ISocialSender>());
            Assert.IsNull(provider.GetService<IWahaGroupAdmin>());
            JsonObject envelope = Incoming(Port(host));
            SocialEndpoint source = new(SocialChannel.WhatsApp, Group);
            SocialPublication? parsed = reader.ReadEvent(Encoding.UTF8.GetBytes(envelope.ToJsonString()), source);
            Assert.IsNotNull(parsed);
            Assert.AreEqual(source, parsed.Source);
            Assert.AreEqual("message-id", parsed.Id);
            Assert.AreEqual("caption", parsed.Text);
            var media = parsed.Media.Single();
            CollectionAssert.AreEqual(Jpeg, (await reader.DownloadAsync(media)).Bytes.ToArray());
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => provider.GetRequiredService<ISocialInboundReader>().DownloadAsync(media));
            envelope["payload"]!["from"] = "2000-11@g.us";
            Assert.IsNull(reader.ReadEvent(Encoding.UTF8.GetBytes(envelope.ToJsonString()), source));
            Assert.ThrowsExactly<ArgumentException>(() => reader.ReadEvent(Encoding.UTF8.GetBytes(envelope.ToJsonString()),
                new(SocialChannel.Facebook, Group)));
            Assert.IsFalse(typeof(ISocialSender).Assembly.GetReferencedAssemblies().Any(a =>
                a.Name!.StartsWith("Niobium.WhatsApp", StringComparison.Ordinal) || a.Name.StartsWith("Niobium.SNS.", StringComparison.Ordinal)));
        }

        [TestMethod]
        public async Task ReaderAcceptsOnlyMatchingGroupEventsAndItsOwnLocalFiles()
        {
            await using WebApplication host = Host();
            int downloads = 0;
            host.MapGet("/api/files/default/test.jpg", (HttpContext ctx) =>
            {
                Assert.AreEqual(ReaderKey, ctx.Request.Headers["X-Api-Key"].ToString());
                downloads++;
                return Results.Bytes(Jpeg, "image/jpeg");
            });
            await host.StartAsync();
            await using ServiceProvider provider = Clients(host);
            IWahaReader reader = provider.GetRequiredService<IWahaReader>();
            JsonObject envelope = Incoming(Port(host));
            WahaMessage? photo = Parse(reader, envelope);
            Assert.IsNotNull(photo);
            Assert.AreEqual("caption", photo.Text);
            Assert.AreEqual("image/jpeg", photo.ImageContentType);
            Assert.AreEqual("message-id", photo.MessageId);
            Assert.AreEqual(1700000000L, photo.Timestamp.ToUnixTimeSeconds());
            WahaImage downloaded = await reader.DownloadImageAsync(photo);
            CollectionAssert.AreEqual(Jpeg, downloaded.Bytes.ToArray());
            IWahaReader other = provider.GetRequiredService<IWahaReader>();
            await Assert.ThrowsAsync<ArgumentException>(() => other.DownloadImageAsync(photo));
            JsonObject payload = envelope["payload"]!.AsObject();
            payload["_data"]!["message"]!["imageMessage"]!["viewOnce"] = true;
            Assert.IsNull(Parse(reader, envelope));
            payload.Remove("_data");
            payload.Remove("media");
            payload["hasMedia"] = false;
            WahaMessage? text = Parse(reader, envelope);
            Assert.IsNotNull(text);
            Assert.IsNull(text.ImageContentType);
            Assert.AreEqual("caption", text.Text);
            payload["fromMe"] = true;
            Assert.IsNull(Parse(reader, envelope));
            payload["fromMe"] = false;
            payload["from"] = "222@g.us";
            Assert.IsNull(Parse(reader, envelope));
            Assert.AreEqual(1, downloads);
        }

        [TestMethod]
        [DataRow("https://example.invalid/api/files/default/test.jpg")]
        [DataRow("http://localhost:3000/api/files/default/../admin.jpg")]
        [DataRow("http://localhost:3000/api/files/default/test.jpg?key=x")]
        [DataRow("http://127.0.0.1:3000/api/files/default/other.jpg")]
        public async Task ReaderNeverFollowsAnEventUrl(string url)
        {
            await using ServiceProvider provider = new ServiceCollection().AddWahaReader(ReaderKey).BuildServiceProvider();
            IWahaReader reader = provider.GetRequiredService<IWahaReader>();
            JsonObject envelope = Incoming(3000);
            envelope["payload"]!["media"]!["url"] = url;
            Assert.ThrowsExactly<WahaException>(() => Parse(reader, envelope));
        }
    }
}
