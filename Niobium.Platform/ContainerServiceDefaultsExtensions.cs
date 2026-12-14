using Azure.Monitor.OpenTelemetry.Exporter;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Niobium.Platform
{
    /// <summary>Explicit ASP.NET Core container hosting defaults, independent of the Functions worker.</summary>
    public static class ContainerServiceDefaultsExtensions
    {
        private const string HealthEndpointPath = "/health";
        private const string AlivenessEndpointPath = "/alive";
        private const string EndpointsMappedKey = "Niobium.Platform.ContainerHealthEndpointsMapped";

        /// <summary>
        /// Registers OpenTelemetry, lifecycle readiness, liveness, service discovery
        /// and HTTP defaults for one host. Repeated calls on the same collection
        /// retain the first configuration. Use this instead of legacy host-level
        /// AddServiceDefaults/AddPlatform; service-level AddPlatform and provider
        /// adapter registrations remain composable with this profile.
        /// </summary>
        public static TBuilder AddContainerServiceDefaults<TBuilder>(
            this TBuilder builder,
            Action<ContainerServiceDefaultsOptions>? configure = null)
            where TBuilder : IHostApplicationBuilder
        {
            ArgumentNullException.ThrowIfNull(builder);

            bool registered = builder.Services.Any(descriptor => descriptor.ServiceType == typeof(Registration));
            if (registered)
            {
                return builder;
            }

            ContainerServiceDefaultsOptions options = new();
            configure?.Invoke(options);
            ContainerTelemetryExporter exporter = SelectExporter(builder.Configuration, options.Exporter);
            string[] activitySources = ValidateNames(options.ActivitySourceNames, nameof(options.ActivitySourceNames));
            string[] meters = ValidateNames(options.MeterNames, nameof(options.MeterNames));

            builder.Logging.AddOpenTelemetry(logging =>
            {
                logging.IncludeFormattedMessage = true;
                logging.IncludeScopes = true;
            });

            string? configuredServiceName = builder.Configuration["OTEL_SERVICE_NAME"];
            if (String.IsNullOrWhiteSpace(configuredServiceName))
            {
                configuredServiceName = builder.Configuration["SERVICE_NAME"];
            }

            string serviceName = String.IsNullOrWhiteSpace(configuredServiceName)
                ? builder.Environment.ApplicationName
                : configuredServiceName;
            string? serviceVersion = builder.Configuration["SERVICE_VERSION"];

            OpenTelemetryBuilder telemetry = builder.Services.AddOpenTelemetry()
                .ConfigureResource(resource => resource
                    .AddService(serviceName, serviceVersion: serviceVersion)
                    .AddAttributes(new Dictionary<string, object>
                    {
                        ["deployment.environment.name"] = builder.Environment.EnvironmentName
                    })
                    // The standard detector runs last so OTEL_SERVICE_NAME and
                    // OTEL_RESOURCE_ATTRIBUTES override fallback resource values.
                    .AddEnvironmentVariableDetector())
                .WithMetrics(metrics =>
                {
                    metrics.AddAspNetCoreInstrumentation()
                        .AddHttpClientInstrumentation()
                        .AddRuntimeInstrumentation();
                    if (meters.Length > 0)
                    {
                        metrics.AddMeter(meters);
                    }
                })
                .WithTracing(tracing =>
                {
                    tracing.AddSource(builder.Environment.ApplicationName)
                        .AddAspNetCoreInstrumentation(instrumentation =>
                        {
                            instrumentation.Filter = context =>
                                !context.Request.Path.StartsWithSegments(HealthEndpointPath)
                                && !context.Request.Path.StartsWithSegments(AlivenessEndpointPath);
                        })
                        .AddHttpClientInstrumentation();
                    if (activitySources.Length > 0)
                    {
                        tracing.AddSource(activitySources);
                    }
                });

            switch (exporter)
            {
                case ContainerTelemetryExporter.Otlp:
                    telemetry.UseOtlpExporter();
                    break;
                case ContainerTelemetryExporter.AzureMonitor:
                    telemetry.UseAzureMonitorExporter(exporterOptions =>
                        exporterOptions.ConnectionString = builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]);
                    break;
            }

            builder.Services.AddHealthChecks()
                .AddCheck("self", () => HealthCheckResult.Healthy(), ["live"])
                .AddApplicationLifecycleHealthCheck("ready");
            builder.Services.AddServiceDiscovery();
            builder.Services.AddPlatformHttpClientDefaults();
            builder.Services.AddSingleton(new Registration());
            return builder;
        }

        /// <summary>
        /// Maps anonymous, status-only probe routes in every environment. The
        /// deployment must control network exposure and configure its actual
        /// platform probes. Readiness includes every registered health check;
        /// liveness includes only checks tagged live. Requires the container profile.
        /// </summary>
        public static WebApplication MapContainerHealthEndpoints(this WebApplication app)
        {
            ArgumentNullException.ThrowIfNull(app);
            Registration? registration = app.Services.GetService<Registration>();
            if (registration is null)
            {
                throw new InvalidOperationException("Call AddContainerServiceDefaults before mapping container health endpoints.");
            }

            IDictionary<string, object?> properties = ((IApplicationBuilder)app).Properties;
            bool mapped = properties.ContainsKey(EndpointsMappedKey);
            if (mapped)
            {
                return app;
            }

            app.MapHealthChecks(HealthEndpointPath, new HealthCheckOptions
            {
                ResultStatusCodes =
                {
                    [HealthStatus.Healthy] = StatusCodes.Status200OK,
                    [HealthStatus.Degraded] = StatusCodes.Status503ServiceUnavailable,
                    [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
                }
            }).AllowAnonymous();
            app.MapHealthChecks(AlivenessEndpointPath, new HealthCheckOptions
            {
                Predicate = registration => registration.Tags.Contains("live")
            }).AllowAnonymous();

            properties[EndpointsMappedKey] = true;
            return app;
        }

        private static ContainerTelemetryExporter SelectExporter(IConfiguration configuration, ContainerTelemetryExporter exporter)
        {
            bool hasOtlp = !String.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
            bool hasAzureMonitor = !String.IsNullOrWhiteSpace(configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]);
            bool knownExporter = Enum.IsDefined(exporter);
            if (!knownExporter)
            {
                throw new ArgumentOutOfRangeException(nameof(exporter), exporter, "Select a supported container telemetry exporter.");
            }

            if (exporter == ContainerTelemetryExporter.Auto)
            {
                return hasOtlp
                    ? ContainerTelemetryExporter.Otlp
                    : hasAzureMonitor ? ContainerTelemetryExporter.AzureMonitor : ContainerTelemetryExporter.None;
            }

            if (exporter == ContainerTelemetryExporter.Otlp && !hasOtlp)
            {
                throw new InvalidOperationException("The OTLP exporter requires OTEL_EXPORTER_OTLP_ENDPOINT.");
            }

            if (exporter == ContainerTelemetryExporter.AzureMonitor && !hasAzureMonitor)
            {
                throw new InvalidOperationException("The Azure Monitor exporter requires APPLICATIONINSIGHTS_CONNECTION_STRING.");
            }

            return exporter;
        }

        private static string[] ValidateNames(IEnumerable<string> names, string parameterName)
        {
            string[] snapshot = names.Distinct(StringComparer.Ordinal).ToArray();
            bool invalid = snapshot.Any(String.IsNullOrWhiteSpace);
            if (invalid)
            {
                throw new ArgumentException("Instrumentation names must not be empty or whitespace.", parameterName);
            }

            return snapshot;
        }

        private sealed class Registration;
    }
}