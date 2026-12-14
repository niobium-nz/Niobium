using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using Azure.Core.Pipeline;
using Azure.Monitor.OpenTelemetry.Exporter;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Niobium.Platform;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Niobium.Platform.Tests
{
    [TestClass]
    [DoNotParallelize]
    public sealed class ContainerTelemetryTests
    {
        [TestMethod]
        public async Task UnconfiguredServiceIdentity_UsesTheApplicationNameForAllSignals()
        {
            using EnvironmentVariables scope = new(new Dictionary<string, string?>
            {
                ["OTEL_SERVICE_NAME"] = null,
                ["OTEL_RESOURCE_ATTRIBUTES"] = null
            });
            WebApplicationBuilder builder = ContainerServiceDefaultsTests.CreateBuilder();
            builder.AddContainerServiceDefaults(options => options.Exporter = ContainerTelemetryExporter.None);
            await using WebApplication app = builder.Build();
            Resource traceResource = app.Services.GetRequiredService<TracerProvider>().GetResource();
            Resource metricResource = app.Services.GetRequiredService<MeterProvider>().GetResource();

            Assert.AreEqual(builder.Environment.ApplicationName, Attribute(traceResource, "service.name"));
            Assert.AreEqual(builder.Environment.ApplicationName, Attribute(metricResource, "service.name"));
            Assert.AreEqual("Production", Attribute(traceResource, "deployment.environment.name"));
            Assert.AreNotEqual("1.0.0-prerelease", Attribute(traceResource, "service.version"));
        }

        [TestMethod]
        [DataRow(null, "attribute-service")]
        [DataRow("standard-service", "standard-service")]
        public async Task StandardOtelIdentity_OverridesLegacyFallbackAndPreservesResourceAttributes(
            string? serviceName, string expectedName)
        {
            using EnvironmentVariables scope = new(new Dictionary<string, string?>
            {
                ["OTEL_SERVICE_NAME"] = serviceName,
                ["OTEL_RESOURCE_ATTRIBUTES"] = "service.name=attribute-service,service.version=2026.12,custom.key=kept,deployment.environment.name=TEST"
            });
            WebApplicationBuilder builder = ContainerServiceDefaultsTests.CreateBuilder();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SERVICE_NAME"] = "legacy-fallback",
                ["SERVICE_VERSION"] = "legacy-version",
                ["OTEL_SERVICE_NAME"] = serviceName,
                ["OTEL_RESOURCE_ATTRIBUTES"] = "service.name=attribute-service,service.version=2026.12,custom.key=kept,deployment.environment.name=TEST"
            });
            builder.AddContainerServiceDefaults(options => options.Exporter = ContainerTelemetryExporter.None);
            await using WebApplication app = builder.Build();
            Resource resource = app.Services.GetRequiredService<TracerProvider>().GetResource();

            Assert.AreEqual(expectedName, Attribute(resource, "service.name"));
            Assert.AreEqual("2026.12", Attribute(resource, "service.version"));
            Assert.AreEqual("kept", Attribute(resource, "custom.key"));
            Assert.AreEqual("TEST", Attribute(resource, "deployment.environment.name"));
        }

        [TestMethod]
        public async Task ExplicitNone_IgnoresUnusedExporterSettings()
        {
            WebApplicationBuilder builder = ContainerServiceDefaultsTests.CreateBuilder();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "not-an-absolute-uri",
                ["APPLICATIONINSIGHTS_CONNECTION_STRING"] = "not-a-connection-string"
            });
            builder.AddContainerServiceDefaults(options => options.Exporter = ContainerTelemetryExporter.None);
            await using WebApplication app = builder.Build();

            Assert.IsNotNull(app.Services.GetRequiredService<TracerProvider>());
            Assert.IsNotNull(app.Services.GetRequiredService<MeterProvider>());
        }

        [TestMethod]
        [DataRow(ContainerTelemetryExporter.Otlp, "OTEL_EXPORTER_OTLP_ENDPOINT")]
        [DataRow(ContainerTelemetryExporter.AzureMonitor, "APPLICATIONINSIGHTS_CONNECTION_STRING")]
        public void ExplicitExporter_RequiresItsOwnConfiguration(ContainerTelemetryExporter exporter, string expectedKey)
        {
            WebApplicationBuilder builder = ContainerServiceDefaultsTests.CreateBuilder();

            InvalidOperationException exception = Assert.ThrowsExactly<InvalidOperationException>(
                () => builder.AddContainerServiceDefaults(options => options.Exporter = exporter));

            StringAssert.Contains(exception.Message, expectedKey);
        }

        [TestMethod]
        public void UnknownExporter_IsRejectedBeforeRegisteringTheProfile()
        {
            WebApplicationBuilder builder = ContainerServiceDefaultsTests.CreateBuilder();
            _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(
                () => builder.AddContainerServiceDefaults(options => options.Exporter = (ContainerTelemetryExporter)99));

            builder.AddContainerServiceDefaults(options => options.Exporter = ContainerTelemetryExporter.None);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void EmptyInstrumentationName_IsRejected(bool activitySource)
        {
            WebApplicationBuilder builder = ContainerServiceDefaultsTests.CreateBuilder();

            ArgumentException exception = Assert.ThrowsExactly<ArgumentException>(() => builder.AddContainerServiceDefaults(options =>
            {
                options.Exporter = ContainerTelemetryExporter.None;
                if (activitySource)
                {
                    options.ActivitySourceNames.Add(" ");
                }
                else
                {
                    options.MeterNames.Add(" ");
                }
            }));

            Assert.AreEqual(activitySource ? "ActivitySourceNames" : "MeterNames", exception.ParamName);
        }

        [TestMethod]
        public async Task AdditionalActivitySource_IsCollectedWithoutAnExporter()
        {
            const string extraSourceName = "Niobium.Container.Tests.Extra";
            CapturingActivityProcessor capture = new();
            WebApplicationBuilder builder = ContainerServiceDefaultsTests.CreateBuilder();
            builder.AddContainerServiceDefaults(options =>
            {
                options.Exporter = ContainerTelemetryExporter.None;
                options.ActivitySourceNames.Add(extraSourceName);
            });
            builder.Services.AddOpenTelemetry().WithTracing(tracing => tracing
                .SetSampler(new AlwaysOnSampler()).AddProcessor(capture));
            await using WebApplication app = builder.Build();
            _ = app.Services.GetRequiredService<TracerProvider>();
            using ActivitySource source = new(extraSourceName);
            using ActivitySource omitted = new("Niobium.Container.Tests.NotConfigured");
            using (Activity? activity = source.StartActivity("configured-operation"))
            {
                Assert.IsNotNull(activity);
            }
            using (Activity? activity = omitted.StartActivity("unconfigured-operation"))
            {
                Assert.IsNull(activity);
            }

            Assert.IsTrue(capture.Activities.Any(activity => activity.DisplayName == "configured-operation"));
        }

        [TestMethod]
        public async Task AdditionalMeter_IsCollectedWithoutAnExporter()
        {
            const string meterName = "Niobium.Container.Tests.Metrics";
            CapturingMetricExporter capture = new();
            BaseExportingMetricReader reader = new(capture);
            WebApplicationBuilder builder = ContainerServiceDefaultsTests.CreateBuilder();
            builder.AddContainerServiceDefaults(options =>
            {
                options.Exporter = ContainerTelemetryExporter.None;
                options.MeterNames.Add(meterName);
            });
            builder.Services.AddOpenTelemetry().WithMetrics(metrics => metrics.AddReader(reader));
            await using WebApplication app = builder.Build();
            _ = app.Services.GetRequiredService<MeterProvider>();
            using Meter meter = new(meterName);
            using Meter omitted = new("Niobium.Container.Tests.NotConfigured");
            meter.CreateCounter<long>("configured-counter").Add(1);
            omitted.CreateCounter<long>("unconfigured-counter").Add(1);

            Assert.IsTrue(reader.Collect(1000));
            Assert.IsTrue(capture.Names.Contains("configured-counter"));
            Assert.IsFalse(capture.Names.Contains("unconfigured-counter"));
        }

        [TestMethod]
        [DataRow(ContainerTelemetryExporter.Auto, false, false, "none")]
        [DataRow(ContainerTelemetryExporter.Auto, true, false, "otlp")]
        [DataRow(ContainerTelemetryExporter.Auto, false, true, "azure")]
        [DataRow(ContainerTelemetryExporter.Auto, true, true, "otlp")]
        [DataRow(ContainerTelemetryExporter.Otlp, true, true, "otlp")]
        [DataRow(ContainerTelemetryExporter.AzureMonitor, true, true, "azure")]
        [DataRow(ContainerTelemetryExporter.None, true, true, "none")]
        public async Task ExportSelection_UsesExactlyOneConfiguredRouteWithFakeTransports(
            ContainerTelemetryExporter exporter, bool hasOtlp, bool hasAzure, string expectedRoute)
        {
            const string otlpEndpoint = "https://otlp.example.invalid:4318";
            // Each case owns a distinct synthetic resource and fake transport;
            // it must not reuse a previous host's exporter client identity.
            int resourceIdentity = ((int)exporter * 100) + (hasOtlp ? 10 : 0) + (hasAzure ? 1 : 0) + 1;
            string azureConnection = $"InstrumentationKey=00000000-0000-0000-0000-{resourceIdentity:D12};IngestionEndpoint=https://ingestion.example.invalid/";
            using EnvironmentVariables scope = new(new Dictionary<string, string?>
            {
                // The explicit OTLP case verifies an endpoint supplied only through IConfiguration.
                ["OTEL_EXPORTER_OTLP_ENDPOINT"] = hasOtlp && exporter != ContainerTelemetryExporter.Otlp ? otlpEndpoint : null,
                ["OTEL_EXPORTER_OTLP_PROTOCOL"] = "http/protobuf",
                ["OTEL_EXPORTER_OTLP_TRACES_ENDPOINT"] = null,
                ["OTEL_EXPORTER_OTLP_METRICS_ENDPOINT"] = null,
                ["OTEL_EXPORTER_OTLP_LOGS_ENDPOINT"] = null
            });
            using CapturingHttpHandler transport = new();
            using HttpClient azureClient = new(transport, disposeHandler: false);
            WebApplicationBuilder builder = ContainerServiceDefaultsTests.CreateBuilder();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OTEL_EXPORTER_OTLP_ENDPOINT"] = hasOtlp ? otlpEndpoint : null,
                ["APPLICATIONINSIGHTS_CONNECTION_STRING"] = hasAzure ? azureConnection : null
            });
            builder.AddContainerServiceDefaults(options => options.Exporter = exporter);
            builder.Services.PostConfigureAll<OtlpExporterOptions>(options =>
            {
                options.Protocol = OtlpExportProtocol.HttpProtobuf;
                options.HttpClientFactory = () => new HttpClient(transport, disposeHandler: false);
            });
            builder.Services.PostConfigureAll<AzureMonitorExporterOptions>(options =>
            {
                options.Transport = new HttpClientTransport(azureClient);
                options.EnableLiveMetrics = false;
                options.DisableOfflineStorage = true;
            });
            CapturingActivityProcessor capture = new();
            builder.Services.AddOpenTelemetry().WithTracing(tracing => tracing.SetSampler(new AlwaysOnSampler()).AddProcessor(capture));
            await using WebApplication app = builder.Build();
            await app.StartAsync();
            try
            {
                TracerProvider provider = app.Services.GetRequiredService<TracerProvider>();
                using ActivitySource source = new(builder.Environment.ApplicationName);
                using (Activity? activity = source.StartActivity("synthetic-export-route"))
                {
                    Assert.IsNotNull(activity);
                    Assert.IsTrue(activity.Recorded);
                }
                Assert.IsTrue(provider.ForceFlush(5000));
                Assert.IsTrue(capture.Activities.Any(activity => activity.DisplayName == "synthetic-export-route"));

                string[] hosts = transport.Requests.Select(uri => uri.Host).Distinct(StringComparer.Ordinal).ToArray();
                string[] expectedHosts = expectedRoute switch
                {
                    "otlp" => ["otlp.example.invalid"],
                    "azure" => ["ingestion.example.invalid"],
                    _ => []
                };
                CollectionAssert.AreEquivalent(expectedHosts, hosts);
            }
            finally
            {
                await app.StopAsync();
            }
        }

        [TestMethod]
        public async Task ProbeRequests_AreExcludedFromServerTracesButApplicationRequestsRemain()
        {
            TaskCompletionSource businessRequestCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            CapturingActivityProcessor capture = new()
            {
                ActivityEnded = activity =>
                {
                    if (activity.Kind == ActivityKind.Server && Equals(activity.GetTagItem("http.route"), "/business"))
                    {
                        businessRequestCompleted.TrySetResult();
                    }
                }
            };
            WebApplicationBuilder builder = ContainerServiceDefaultsTests.CreateBuilder();
            builder.AddContainerServiceDefaults(options => options.Exporter = ContainerTelemetryExporter.None);
            builder.Services.AddOpenTelemetry().WithTracing(tracing => tracing
                .SetSampler(new AlwaysOnSampler()).AddProcessor(capture));
            await using WebApplication app = builder.Build();
            app.MapContainerHealthEndpoints();
            app.MapGet("/business", () => Results.Ok("synthetic"));
            await app.StartAsync();
            try
            {
                using HttpClient client = ContainerServiceDefaultsTests.CreateClient(app);
                foreach (string path in new[] { "/health", "/alive", "/business" })
                {
                    using HttpResponseMessage response = await client.GetAsync(path);
                    response.EnsureSuccessStatusCode();
                }

                // A client can receive its response before the server activity has ended.
                await businessRequestCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                TracerProvider provider = app.Services.GetRequiredService<TracerProvider>();
                Assert.IsTrue(provider.ForceFlush(1000));
                Activity[] serverRequests = capture.Activities.Where(activity => activity.Kind == ActivityKind.Server).ToArray();
                Assert.AreEqual(1, serverRequests.Length);
                Assert.AreEqual("/business", serverRequests[0].GetTagItem("http.route"));
            }
            finally
            {
                await app.StopAsync();
            }
        }

        private static object? Attribute(Resource resource, string name)
            => resource.Attributes.FirstOrDefault(attribute => attribute.Key == name).Value;

        private sealed class CapturingActivityProcessor : BaseProcessor<Activity>
        {
            public ConcurrentQueue<Activity> Activities { get; } = new();
            public Action<Activity>? ActivityEnded { get; init; }

            public override void OnEnd(Activity data)
            {
                this.Activities.Enqueue(data);
                this.ActivityEnded?.Invoke(data);
            }
        }

        private sealed class CapturingMetricExporter : BaseExporter<Metric>
        {
            public ConcurrentQueue<string> Names { get; } = new();

            public override ExportResult Export(in Batch<Metric> batch)
            {
                foreach (Metric metric in batch)
                {
                    this.Names.Enqueue(metric.Name);
                }
                return ExportResult.Success;
            }
        }

        private sealed class CapturingHttpHandler : HttpMessageHandler
        {
            public ConcurrentQueue<Uri> Requests { get; } = new();

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(this.Send(request, cancellationToken));

            protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Uri uri = request.RequestUri ?? throw new AssertFailedException("An export request needs a URI.");
                this.Requests.Enqueue(uri);
                HttpResponseMessage response = new(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = uri.Host == "otlp.example.invalid"
                        ? new ByteArrayContent([])
                        : new StringContent("{\"itemsReceived\":1,\"itemsAccepted\":1,\"errors\":[]}")
                };
                return response;
            }
        }

        private sealed class EnvironmentVariables : IDisposable
        {
            private readonly Dictionary<string, string?> previous = new(StringComparer.Ordinal);

            public EnvironmentVariables(IReadOnlyDictionary<string, string?> values)
            {
                foreach (KeyValuePair<string, string?> value in values)
                {
                    this.previous.Add(value.Key, Environment.GetEnvironmentVariable(value.Key));
                    Environment.SetEnvironmentVariable(value.Key, value.Value);
                }
            }

            public void Dispose()
            {
                foreach (KeyValuePair<string, string?> value in this.previous)
                {
                    Environment.SetEnvironmentVariable(value.Key, value.Value);
                }
            }
        }
    }
}