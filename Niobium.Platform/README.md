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

### Unhandled repository failures at the HTTP boundary

With the shared `UsePlatform` middleware, an unhandled provider-neutral `RepositoryFailureException` returns a fixed HTTP 503 JSON error with `no-store` / `no-cache`. The boundary clears pre-start response metadata (including separate response trailers) and seekable buffered bodies; it restores only security/CORS policy headers captured on entry, then sanitizes again after downstream response-start callbacks. Outer trusted host middleware should own security/CORS callbacks and any custom response buffering. The response does not expose the provider exception, stale entity-specific response metadata, internal failure classification or write outcome. Logs record only the bounded semantic kind and write outcome. Dependency access denial is not a caller-authentication decision; the fallback does not set a challenge or a retry hint. Application/domain code still owns any deliberate business-specific translation into `ApplicationException` and must reconcile uncertain mutation outcomes before retrying or releasing durable fences.

If the request is already cancelled, its response started, response metadata or a downstream response buffer cannot be reset, or pipe-writer bytes are pending or cannot be checked, the middleware does not append a replacement response. If serializing or flushing the fixed error encounters a response I/O failure or cancellation, it does not attempt a second write. It propagates a sanitized typed failure preserving the semantic kind and mutation outcome. An unchanged non-seekable server body relies on the standard host `HasStarted` contract; custom outer buffers must honor that contract or provide a resettable body. A 503 indicates an unsuccessful request, **not** evidence that a write was never committed. The adapter does not retry writes, mint partial identity claims, or enable semantic mode for any repository. Consumers must separately verify every host and failure path before opting in to `StorageTableOptions.ReportSemanticFailures` (default off).

## Development and release

Use a feature branch and the repository's [PR approval and release handoff](../docs/pr-approval-handoff.md). The platform test project includes HTTP, identity and container-default regression tests. PR CI builds/tests without publishing; verified package publication must precede consumer adoption.

## License

See the MIT [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE).
