# Architecture decision: capability ownership and provider adapters

Status: accepted architectural direction; individual migrations are tracked and
verified separately. This guide does not claim that every existing module
already follows the rule.

## Decision

<a id="rule-capabilities"></a>

<!-- rule:capabilities -->
Define the smallest supported operation in the shared capability package. Keep vendor types, configuration, credentials and protocol translation in the adapter. Let the host select and authorize each provider. Specify cancellation, ownership and uncertain outcomes.
<!-- /rule -->

Niobium defines consumer-facing contracts by capability, not infrastructure.
Application flows depend on the shared package and describe what they need.
Provider-specific projects implement those contracts and translate their results.
A host composition root explicitly chooses, configures and authorizes the
provider. Dependency direction is one-way:

```text
application flow --> Niobium capability contract <-- infrastructure adapter
                         ^                              ^
                         +---------- composition -------+
```

For example, `Niobium.Device.IIoTCommander` is implemented by the IoT Hub
adapter. `Niobium.Messaging` owns messaging semantics, while Service Bus owns
SDK connection, queue routing, native error translation and settlement mapping.

## Missing capability

Before adding an interface or DTO to an adapter, identify the consumer use case.
Reuse an existing abstraction if it describes the same behavior. Otherwise add
the smallest neutral capability to the owning Niobium package. Split optional
operations when providers legitimately differ (publish, callback handling,
manual receive, inspection, native administration). Do not implement imaginary
support, throw for required methods, or broaden an interface to every feature
of one vendor. Provider-specific configuration, SDK types, wire error names,
credentials and protocol codecs belong in their boundary. Native-only
configuration and operations may need a separate explicitly selected adapter
extension; ordinary application flows must not be forced to reference it.

Niobium-owned contracts specify data meaning, identity, authority, supported
operations, ownership, cancellation, failure/unknown outcomes and delivery
semantics. A protocol name or enum may be a domain-level value where it really
matters; it is not a substitute for a provider-owned request/response type.

## Example

A neutral application project references only `Niobium.Messaging` and its
business Contracts package:

```csharp
public sealed class ForwardOrder(IMessagePublisher<OrderReady> publisher)
{
    public Task ForwardAsync(OrderReady order, CancellationToken token)
        => publisher.PublishAsync(order, token);
}

public sealed class HandleOrder(IOrderDomain domain) : IMessageHandler<OrderReady>
{
    public Task HandleAsync(OrderReady order, CancellationToken token)
        => domain.ProcessAsync(order, token);
}
```

The Dapr host registers its publisher at composition and the neutral handler as
a scoped service; only the host calls `MapDaprQueue`. When `OrderReady`
implements `IDomainEvent`, a Service Bus host can instead register the broker
and use the shared `BrokerMessagePublisher` to publish. It cannot automatically
host a push handler without a trigger or callback integration. See [messaging](messaging.md).
Framework tests exercise the same publication facade through an adapter and a
provider-free fake; wire formats and queue names remain unchanged.

## Review checklist

- Can an ordinary consumer compile with just the capability package?
- Are dependency arrows pointed towards the shared contract, not the vendor?
- Are provider-specific types and options limited to composition/native edges?
- Does a capability's documented support match actual tested behavior?
- Are authority, unknown outcomes, cleanup and completion semantics explicit?
- Are the adapter and neutral contract tests both present?
- Is a public NuGet/wire/storage/queue migration staged separately and verified
  against the actually released dependency graph?

Do not silently remove the previous API or change deployed wire values. Follow
[package upgrades](package-upgrades.md) and [release handoff](pr-approval-handoff.md).
