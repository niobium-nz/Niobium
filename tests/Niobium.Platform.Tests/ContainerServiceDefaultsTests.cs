using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Niobium.Platform;

namespace Niobium.Platform.Tests
{
    [TestClass]
    [DoNotParallelize]
    public sealed class ContainerServiceDefaultsTests
    {
        [TestMethod]
        [DataRow("Development")]
        [DataRow("Staging")]
        [DataRow("Production")]
        public async Task ContainerProbes_AreAvailableInEveryEnvironment(string environment)
        {
            WebApplicationBuilder builder = CreateBuilder(environment);
            builder.AddContainerServiceDefaults(options => options.Exporter = ContainerTelemetryExporter.None);
            builder.Services.AddAuthorization(options => options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser().Build());
            await using WebApplication app = builder.Build();
            app.UseAuthorization();
            app.MapContainerHealthEndpoints();
            await app.StartAsync();
            try
            {
                using HttpClient client = CreateClient(app);
                foreach (string path in new[] { "/alive", "/health" })
                {
                    using HttpResponseMessage response = await client.GetAsync(path);
                    Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, path);
                    Assert.AreEqual("Healthy", await response.Content.ReadAsStringAsync());
                    Assert.IsTrue(response.Headers.CacheControl?.NoStore == true, path);
                }
            }
            finally
            {
                await app.StopAsync();
            }
        }

        [TestMethod]
        [DataRow(HealthStatus.Unhealthy, "Unhealthy")]
        [DataRow(HealthStatus.Degraded, "Degraded")]
        public async Task DependencyFailure_RejectsReadinessWithoutFailingLivenessOrLeakingDetails(
            HealthStatus dependencyStatus, string expectedBody)
        {
            const string privateDetail = "synthetic-private-credential-reference";
            WebApplicationBuilder builder = CreateBuilder("Production");
            builder.AddContainerServiceDefaults(options => options.Exporter = ContainerTelemetryExporter.None);
            builder.Services.AddHealthChecks().AddCheck("dependency", () => new HealthCheckResult(
                dependencyStatus, privateDetail, new InvalidOperationException(privateDetail),
                new Dictionary<string, object> { ["private-detail"] = privateDetail }), ["ready"]);
            await using WebApplication app = builder.Build();
            app.MapContainerHealthEndpoints();
            await app.StartAsync();
            try
            {
                using HttpClient client = CreateClient(app);
                using HttpResponseMessage readiness = await client.GetAsync("/health");
                using HttpResponseMessage liveness = await client.GetAsync("/alive");
                string body = await readiness.Content.ReadAsStringAsync();

                Assert.AreEqual(HttpStatusCode.ServiceUnavailable, readiness.StatusCode);
                Assert.AreEqual(expectedBody, body);
                Assert.IsFalse(body.Contains(privateDetail, StringComparison.Ordinal));
                Assert.AreEqual(HttpStatusCode.OK, liveness.StatusCode);
                Assert.AreEqual("Healthy", await liveness.Content.ReadAsStringAsync());
            }
            finally
            {
                await app.StopAsync();
            }
        }

        [TestMethod]
        public async Task LifecycleReadiness_FollowsStartedAndStoppingState()
        {
            WebApplicationBuilder builder = CreateBuilder("Production");
            builder.AddContainerServiceDefaults(options => options.Exporter = ContainerTelemetryExporter.None);
            await using WebApplication app = builder.Build();
            app.MapContainerHealthEndpoints();
            HealthCheckService healthChecks = app.Services.GetRequiredService<HealthCheckService>();

            HealthReport beforeStart = await healthChecks.CheckHealthAsync();
            HealthReport initialLiveness = await healthChecks.CheckHealthAsync(registration => registration.Tags.Contains("live"));
            Assert.AreEqual(HealthStatus.Unhealthy, beforeStart.Status);
            Assert.AreEqual(HealthStatus.Healthy, initialLiveness.Status);

            await app.StartAsync();
            try
            {
                HealthReport running = await healthChecks.CheckHealthAsync();
                Assert.AreEqual(HealthStatus.Healthy, running.Status);

                app.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
                HealthReport stopping = await healthChecks.CheckHealthAsync();
                HealthReport stoppingLiveness = await healthChecks.CheckHealthAsync(registration => registration.Tags.Contains("live"));
                Assert.AreEqual(HealthStatus.Unhealthy, stopping.Status);
                Assert.AreEqual(HealthStatus.Healthy, stoppingLiveness.Status);
            }
            finally
            {
                await app.StopAsync();
            }
        }

        [TestMethod]
        public async Task MultipleHosts_OwnIndependentLifecycleRegistrations()
        {
            WebApplicationBuilder firstBuilder = CreateBuilder("Production");
            WebApplicationBuilder secondBuilder = CreateBuilder("Production");
            firstBuilder.AddContainerServiceDefaults(options => options.Exporter = ContainerTelemetryExporter.None);
            secondBuilder.AddContainerServiceDefaults(options => options.Exporter = ContainerTelemetryExporter.None);
            await using WebApplication first = firstBuilder.Build();
            await using WebApplication second = secondBuilder.Build();
            HealthCheckService firstChecks = first.Services.GetRequiredService<HealthCheckService>();
            HealthCheckService secondChecks = second.Services.GetRequiredService<HealthCheckService>();

            await first.StartAsync();
            try
            {
                Assert.AreEqual(HealthStatus.Healthy, (await firstChecks.CheckHealthAsync()).Status);
                Assert.AreEqual(HealthStatus.Unhealthy, (await secondChecks.CheckHealthAsync()).Status);
                await second.StartAsync();
                try
                {
                    first.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
                    Assert.AreEqual(HealthStatus.Unhealthy, (await firstChecks.CheckHealthAsync()).Status);
                    Assert.AreEqual(HealthStatus.Healthy, (await secondChecks.CheckHealthAsync()).Status);
                }
                finally
                {
                    await second.StopAsync();
                }
            }
            finally
            {
                await first.StopAsync();
            }
        }

        [TestMethod]
        public async Task RepeatedContainerRegistrationAndMapping_DoNotDuplicateChecksRoutesOrHttpPipelines()
        {
            WebApplicationBuilder builder = CreateBuilder("Production");
            builder.AddContainerServiceDefaults(options => options.Exporter = ContainerTelemetryExporter.None);
            builder.AddContainerServiceDefaults(options => throw new AssertFailedException("First registration must own configuration."));
            await using WebApplication app = builder.Build();
            app.MapContainerHealthEndpoints();
            app.MapContainerHealthEndpoints();
            RouteEndpoint[] endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
                .OfType<RouteEndpoint>().ToArray();
            Assert.AreEqual(2, endpoints.Length);
            CollectionAssert.AreEquivalent(new[] { "/alive", "/health" },
                endpoints.Select(endpoint => endpoint.RoutePattern.RawText!).ToArray());
            Assert.IsTrue(endpoints.All(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() != null));

            HealthReport health = await app.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync();
            Assert.AreEqual(2, health.Entries.Count);
            Assert.AreEqual(1, CountResilienceHandlers(app.Services));
        }

        [TestMethod]
        public async Task MappingWithoutContainerRegistration_FailsClearly()
        {
            WebApplicationBuilder builder = CreateBuilder("Production");
            await using WebApplication app = builder.Build();

            InvalidOperationException exception = Assert.ThrowsExactly<InvalidOperationException>(() => app.MapContainerHealthEndpoints());

            StringAssert.Contains(exception.Message, "AddContainerServiceDefaults");
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task SharedPlatformServices_ComposeWithContainerHttpDefaults(bool platformFirst)
        {
            WebApplicationBuilder builder = CreateBuilder("Production");
            if (platformFirst)
            {
                builder.Services.AddPlatform();
            }
            builder.AddContainerServiceDefaults(options => options.Exporter = ContainerTelemetryExporter.None);
            if (!platformFirst)
            {
                builder.Services.AddPlatform();
            }
            await using WebApplication app = builder.Build();

            Assert.AreEqual(1, CountResilienceHandlers(app.Services));
            using HttpClient client = app.Services.GetRequiredService<IHttpClientFactory>().CreateClient("provider");
            Assert.IsNotNull(client);
        }

        [TestMethod]
        public async Task SharedHttpDefaults_RegisterOnePipelineWhenLegacyCompositionRepeats()
        {
            WebApplicationBuilder builder = CreateBuilder("Production");
            builder.AddServiceDefaults();
            builder.AddServiceDefaults();
            await using WebApplication app = builder.Build();

            // Exercise the always-invoked shared HTTP registration independently
            // of AddPlatform's pre-existing process-wide registration guard.
            Assert.AreEqual(1, CountResilienceHandlers(app.Services));
            using HttpClient client = app.Services.GetRequiredService<IHttpClientFactory>().CreateClient("provider");
            Assert.IsNotNull(client);
        }

        [TestMethod]
        [DataRow("Development", HttpStatusCode.OK)]
        [DataRow("Production", HttpStatusCode.NotFound)]
        public async Task LegacyEndpointHelper_RemainsDevelopmentOnly(string environment, HttpStatusCode expectedStatus)
        {
            WebApplicationBuilder builder = CreateBuilder(environment);
            builder.AddServiceDefaults();
            await using WebApplication app = builder.Build();
            app.MapDefaultEndpoints();
            await app.StartAsync();
            try
            {
                using HttpClient client = CreateClient(app);
                using HttpResponseMessage health = await client.GetAsync("/health");
                using HttpResponseMessage alive = await client.GetAsync("/alive");
                Assert.AreEqual(expectedStatus, health.StatusCode);
                Assert.AreEqual(expectedStatus, alive.StatusCode);
            }
            finally
            {
                await app.StopAsync();
            }
        }

        internal static WebApplicationBuilder CreateBuilder(string environment = "Production")
        {
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            {
                EnvironmentName = environment,
                ApplicationName = typeof(ContainerServiceDefaultsTests).Assembly.FullName
            });
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddInMemoryCollection();
            builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            return builder;
        }

        internal static HttpClient CreateClient(WebApplication app)
        {
            return new HttpClient(new SocketsHttpHandler { UseProxy = false })
            {
                BaseAddress = new Uri(app.Urls.Single()),
                Timeout = TimeSpan.FromSeconds(10)
            };
        }

        private static int CountResilienceHandlers(IServiceProvider services)
        {
            HttpMessageHandler handler = services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler("provider");
            int count = 0;
            while (handler is DelegatingHandler wrapper)
            {
                if (wrapper is ResilienceHandler)
                {
                    count++;
                }
                handler = wrapper.InnerHandler!;
            }
            return count;
        }
    }
}