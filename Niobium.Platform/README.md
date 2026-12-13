# Niobium.Platform

Niobium.Platform provides shared ASP.NET Core host composition, OpenTelemetry, health checks, HTTP defaults and application infrastructure. Azure Functions integration lives in the separate `Niobium.Platform.Functions` package.

## Container service defaults

For an ASP.NET Core service hosted by Azure Container Apps or Podman:

```csharp
using Microsoft.AspNetCore.Builder;
using Niobium.Platform;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.AddContainerServiceDefaults(options =>
{
    options.ActivitySourceNames.Add("MyApplication");
    options.MeterNames.Add("MyApplication");
});

WebApplication app = builder.Build();
app.MapContainerHealthEndpoints();
app.Run();
```

This opt-in profile registers Aspire-style OpenTelemetry instrumentation, lifecycle readiness, process liveness, HTTP resilience and service discovery. It maps minimal anonymous probes in every environment:

| Route | Purpose |
| --- | --- |
| `/alive` | Process liveness; only checks tagged `live`. |
| `/health` | Aggregate readiness including the host lifecycle; HTTP 503 for Degraded or Unhealthy. |

`ContainerTelemetryExporter.Auto` selects configured OTLP first, otherwise direct Azure Monitor, otherwise no exporter. Standard OpenTelemetry service/resource environment settings override fallback identity. Additional application activity sources and meters are configurable. The runtime does not provision an Azure telemetry destination or platform probes.

Use one host-default profile per host. Ordinary `IServiceCollection.AddPlatform()` and Niobium adapter composition share HTTP-default registration with the container profile, preventing duplicate default resilience pipelines. Existing broader platform modules retain their documented composition/lifetime caveats.

See [container hosting](../docs/container-hosting.md) for exporter choices, endpoint exposure, ACA/Dapr configuration, compatibility and release requirements. These APIs require a published package containing this source change; a source checkout does not establish consumer availability.

## Existing composition APIs

`builder.AddServiceDefaults()` provides generic telemetry and health registrations. Its existing `app.MapDefaultEndpoints()` maps health routes only in Development. Those behaviors remain available for existing consumers.

`builder.AddPlatform()` in the `Niobium.Platform` namespace composes broader ASP.NET Core services such as controllers, OpenAPI and platform infrastructure; `app.UsePlatform()` installs the associated middleware. Inspect the [composition guide](../docs/architecture-and-conventions.md) before adopting its forwarding or authorization assumptions.

Functions hosts use the separate package's entry point and worker middleware. Do not add Functions-worker registration to an ordinary container web host merely to obtain telemetry or health checks.

## HTTP clients and other infrastructure

For a named or typed client, `.ConfigureAutoRedirect(false)` changes redirect policy without replacing its existing primary handler or resilience pipeline. Redirect and retry ownership remain separate; see [HTTP client configuration](../docs/http-clients.md).

The package also supplies application configuration/cache abstractions, error middleware and extension points used by Niobium adapters. Follow the [developer documentation](../docs/README.md) for actual API ownership, identity/resource boundaries and consumer examples.

## Development and release

Use a feature branch and the repository's [PR approval and release handoff](../docs/pr-approval-handoff.md). The platform test project includes HTTP, identity and container-default regression tests. PR CI builds/tests without publishing; verified package publication must precede consumer adoption.

## License

MIT; see [LICENSE](LICENSE).
