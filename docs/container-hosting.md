# Service defaults for ASP.NET Core container hosts

This change adds an explicit container-host profile to `Niobium.Platform`, following Microsoft's [Aspire Service Defaults](https://aspire.dev/get-started/csharp-service-defaults/) and [ASP.NET Core health-check guidance](https://learn.microsoft.com/aspnet/core/host-and-deploy/health-checks?view=aspnetcore-10.0). It supports ordinary ASP.NET Core processes in Azure Container Apps and Podman. It does not provision containers, configure platform probes or prove a deployed service is ready.

The motivating consumer is [intelliman issue #8](https://github.com/niobium-nz/intelliman/issues/8). Framework source, a published package, consumer adoption and a live Azure proof are separate outcomes. Follow the [package-release process](package-upgrades.md) before changing a consumer reference to use these new APIs.

## Existing host APIs and compatibility

A local reproduction against the actual published `Niobium.Platform/5.0.0` package confirmed that `MapDefaultEndpoints()` maps neither probe in Production and that legacy resource configuration overwrites a configured `OTEL_SERVICE_NAME` with `unknown-service`. The [sanitized baseline result](evidence/container-defaults-baseline.json) identifies the package repository commit. Intelliman's existing scaffold already maps its own endpoints; this result describes the shared helper, not a failure of those application-mapped probes.

| Entry point | Responsibility |
| --- | --- |
| `Niobium.Platform` `AddServiceDefaults()` | Generic `IHostApplicationBuilder` telemetry, health registration, HTTP resilience and service discovery. It is already usable by an ASP.NET Core host. |
| `Niobium.Platform` `AddPlatform(IHostApplicationBuilder)` | Broader ASP.NET Core composition, including service defaults, controllers, OpenAPI, forwarded-header settings and platform services. |
| `Niobium.Platform.Functions` `AddPlatform<TBuilder>()` | Functions-worker composition, including the Functions telemetry extension and worker context/middleware adapters. |
| New `AddContainerServiceDefaults()` | Explicit container telemetry and application-lifecycle readiness without the Functions worker or the broader web middleware bundle. |
| Existing `MapDefaultEndpoints()` | Retains its Development-only endpoint mapping. |
| New `MapContainerHealthEndpoints()` | Explicitly maps minimal platform probes in every environment. |

The relevant sources are [generic defaults](../Niobium.Platform/ServiceDefaultsExtensions.cs), [web platform composition](../Niobium.Platform/DependencyModule.cs), [Functions composition](../Niobium.Platform.Functions/DependencyModule.cs) and the [container profile](../Niobium.Platform/ContainerServiceDefaultsExtensions.cs). Namespaces matter because both platform packages expose an `AddPlatform` entry point.

Existing applications retain their telemetry and Development-only endpoint policy unless they opt into the container profile. Do not register both full host-default profiles on the same host. Application adapters that register ordinary platform services remain a supported composition: the shared HTTP-default registration is scoped to the service collection to avoid adding the same resilience pipeline twice. This does not change the selected retry or redirect policy.

## Minimal container composition

<a id="rule-containers"></a>

<!-- rule:containers -->
Select one host profile. Pair AddContainerServiceDefaults with MapContainerHealthEndpoints. Keep dependency checks out of liveness, verify lifecycle readiness separately and choose one export route. Configure probes, Dapr health and scaling in the deployment.
<!-- /rule -->

```csharp
using Microsoft.AspNetCore.Builder;
using Niobium.Platform;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.AddContainerServiceDefaults(options =>
{
    options.Exporter = ContainerTelemetryExporter.Auto;
    options.ActivitySourceNames.Add("Intelliman");
    options.MeterNames.Add("Intelliman");
});

WebApplication app = builder.Build();
app.MapContainerHealthEndpoints();
app.Run();
```

This example selects framework functionality; it does not implement source watching, dispatch, WAHA authentication or queue delivery. Register application checks with `AddHealthChecks()` when their real readiness conditions exist. The new container registration is per service collection; two application hosts do not share a process-wide registration marker.

The API does not install `UsePlatform()` or change proxy trust, business endpoint authorization, CORS or operator identity. Those remain explicit choices in the host. It also does not register a second telemetry distro alongside an existing host-default setup.

## Probe contract

| Route | Checks | HTTP result | Intended use |
| --- | --- | --- | --- |
| `/alive` | Checks tagged `live`, including the process self check | Process health status | ACA liveness; suitable for a process-startup probe. |
| `/health` | All registered checks, including application lifecycle | Healthy: 200; Degraded or Unhealthy: 503 | Readiness, and later an explicitly enabled Dapr app-health probe. |

The profile uses Microsoft's published `Microsoft.Extensions.Diagnostics.HealthChecks.Common` lifecycle implementation. It reports not ready before `ApplicationStarted` and after shutdown begins. A running host with no additional failing checks is ready at the host level. Microsoft's [lifecycle documentation](https://learn.microsoft.com/dotnet/core/diagnostics/diagnostic-health-checks) explains those transitions.

The readiness response intentionally treats Degraded as unavailable. ASP.NET Core's general default treats Degraded as HTTP 200; the container profile makes the stricter readiness decision explicitly. A dependency check should normally be untagged or readiness-only, so its failure does not make `/alive` fail and cause unnecessary process restarts.

Probe responses contain only the aggregate status. They do not include check descriptions, exception messages, data dictionaries, connection strings or account details. Responses retain the health middleware's no-cache behavior. The two probe routes explicitly allow anonymous platform access so an operator sign-in redirect does not make an unhealthy process look successful to an HTTP probe. Business and operator endpoints receive no anonymous-access change.

The application owner must still choose the ingress/network exposure. An endpoint's `Host` header condition alone is not a network security boundary. Expensive provider checks should be bounded or report already maintained application state when that feature is implemented; this profile does not poll WhatsApp or Azure on every probe.

### Readiness does not prove provider availability

For intelliman, Dispatcher readiness must also account for the configured sender's usable WAHA session and the callback's ability to accept work. An authenticated reader on Edge provides no evidence about the independent Azure sender. A Facebook-only Edge has no WhatsApp readiness dependency.

Those provider checks belong to their feature/PoC stages. The initial scaffold must describe its probes as host readiness, not successful WhatsApp authentication, queue access or source capture. No ordering, loop prevention, custom recovery or retry feature is introduced by the shared profile.

## OpenTelemetry behavior

The profile uses one OpenTelemetry setup for logs, traces and metrics. It includes formatted/scoped logs; ASP.NET Core, HttpClient and runtime metrics; ASP.NET Core and HttpClient traces; and the host application's activity source. Consumers can add their own activity-source and meter names through the options shown above. Probe requests are filtered from ASP.NET Core tracing.

Service identity has a useful application-name fallback. Standard `OTEL_SERVICE_NAME` and `OTEL_RESOURCE_ATTRIBUTES` configuration takes precedence over fallback resource values, instead of being overwritten by `unknown-service` or a fabricated release version. Set a meaningful `service.version` through the deployment's resource attributes when publishing a release.

### Choose one export route

| `ContainerTelemetryExporter` | Behavior |
| --- | --- |
| `Auto` | Use OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is configured; otherwise use Azure Monitor when `APPLICATIONINSIGHTS_CONNECTION_STRING` is configured; otherwise install no exporter. |
| `None` | Instrument locally without selecting an exporter. Useful for isolated tests or an explicitly composed custom export pipeline. |
| `Otlp` | Select the OTLP route explicitly; its required endpoint must be configured. |
| `AzureMonitor` | Select the direct Azure Monitor route explicitly; its connection string must be configured. |

When both destination settings are present, Auto selects OTLP. It does not also send a second copy directly to the same Application Insights resource. An application that deliberately needs multiple destinations can own that explicit exporter composition; accidental duplication is not the default.

The direct Azure Monitor path uses the existing exporter package, without installing another full instrumentation distro. Microsoft's current [OpenTelemetry guidance](https://learn.microsoft.com/azure/azure-monitor/app/opentelemetry-enable?tabs=aspnetcore) recommends the Microsoft OpenTelemetry distro for new instrumentation and says existing Azure Monitor distro applications need not migrate. It also warns against initializing both distros. This scoped framework change retains the existing package family and Aspire-style instrumentation instead of migrating every Functions consumer. The exporter package also supplies its sampling and Live Metrics defaults; applications can configure its supported options explicitly. Selecting an exporter does not promise that every trace is retained.

For an ACA managed OpenTelemetry agent, the deployment must configure its destinations and the application must still emit telemetry. Microsoft's [agent documentation](https://learn.microsoft.com/azure/container-apps/opentelemetry-agents) currently lists Application Insights support for logs and traces, but not metrics through that managed-agent destination. Do not report metrics as delivered merely because the OTLP endpoint is set. Choose direct Azure Monitor export or another suitable OTLP metrics destination when end-to-end metrics delivery is required, then verify it in the deployed environment.

## What AppHost and ACA must configure separately

```mermaid
flowchart TB
    AppHost["AppHost deployment definitions"] --> ACA["Container Apps configuration"]
    ACA --> Probes["Startup, liveness and readiness probes"]
    ACA --> Dapr["Dapr app-health settings"]
    Probes --> Alive["/alive: process health"]
    Probes --> Ready["/health: readiness"]
    Dapr --> Ready
    Host["Container host defaults"] --> Alive
    Host --> Ready
    Host --> Telemetry["OpenTelemetry logs, traces and metrics"]
    Telemetry --> OTLP["OTLP destination"]
    Telemetry --> Monitor["Direct Azure Monitor destination"]
```

The two telemetry destinations in the diagram are alternatives selected by the profile. AppHost infrastructure and runtime registrations have different responsibilities:

- Configure actual HTTP probe paths and ports on the application container. ACA allows one probe of each type per container; generated TCP defaults do not prove application readiness. Use the [ACA probe guidance](https://learn.microsoft.com/azure/container-apps/health-probes).
- Choose startup delays, failure thresholds and termination behavior from the application's measured startup/shutdown needs. intelliman's later cold-start PoC must establish the WAHA-related values.
- Enable Dapr app health explicitly and point it at the readiness path if it should gate subscription callbacks. ACA readiness by itself is not a Dapr delivery gate. The [ACA Dapr settings](https://learn.microsoft.com/azure/container-apps/enable-dapr) expose `dapr.appHealth.enabled`, `path`, interval, timeout and threshold.
- Configure queue activation/scale rules independently. A health endpoint does not wake a zero-replica app or install a Service Bus/Dapr binding.
- Provision the selected telemetry destination, resource labels and access separately. A successful local probe or test exporter is not evidence that Azure received data.

For intelliman, the owner confirmed `westus2` and resource prefix `intelliman`. These are consumer deployment inputs, not framework-wide defaults. TEST and PROD remain separately bound. Operator identity and WhatsApp account/group inputs are deliberately deferred.

## Verification and release

The focused test suite covers production/development probe mapping, lifecycle transitions, readiness failures independent of liveness, minimal responses, standard resource identity, exporter selection, HTTP composition, multiple independent hosts and compatibility of existing default endpoints. It uses synthetic hosts and loopback only; no Azure credentials, application posts or telemetry destination are required.

```sh
dotnet build tests/Niobium.Platform.Tests/Niobium.Platform.Tests.csproj --configuration Release
dotnet run --project tests/Niobium.Platform.Tests --configuration Release --no-build -- --report-trx
```

The PR must record the commands and results actually obtained, including existing HTTP and identity regression tests. The new lifecycle dependency is published `Microsoft.Extensions.Diagnostics.HealthChecks.Common` `10.9.0`, matching the framework's existing Extensions baseline. Published package metadata identifies source commit `b10f9c0a081b5dbb7755b8f5592e1d3c3f550a3a`; the existing Azure Monitor exporter `1.8.3` exposes the exporter-only API used here.

The Publish workflow builds/tests PRs without publishing. Reviewed merge and successful publication must precede intelliman's package upgrade and consumer tests. A local candidate or project reference must not be presented as a published dependency. Check intelliman's current project references and deployment evidence for its actual adoption status.
