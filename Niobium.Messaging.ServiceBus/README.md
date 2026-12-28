# Niobium.Messaging.ServiceBus

Azure Service Bus implements the shared Niobium.Messaging capabilities. Ordinary
application code references the shared package and domain event contracts; the
host chooses the transport and authorized configuration.

```csharp
using Niobium.Messaging.ServiceBus;
using Niobium.Messaging;

services.AddMessaging(testMode: false, options: o =>
{
    o.FullyQualifiedNamespace = configuredNamespace;
});
```

The host must supply the correct namespace and authorized environment identity.
Type-derived queue names, configured destinations, provider options and permission
requirements remain unchanged. Use a stable ID on the domain event for
IMessagePublisher<T>; use IMessagingBroker<T> for explicit entry/scheduling/peek
where required. Both are shared contracts. A send response is not a guarantee of
processing, and acceptances can be ambiguous.

For manual receiving, resolve IManualMessagingReceiver<T>. ReceiveAsync returns
a MessageDelivery whose Entry is detached from settlement. AcknowledgeAsync only
after durable success; disposing the delivery cannot complete it. Each item in a
batch owns its own explicit acknowledgement. Older DequeueAsync methods are
removed; migrate callers when upgrading.

Read-only dead-letter inspection is a separate, explicitly configured capability.
Host composition uses ServiceBusDeadLetterInspector for exactly one authorized
namespace and queue. New consumers use IDeadLetterInspector for scanning and
IDeadLetterEvidenceReader for exact point reread. A reference is not authority
or content proof. Adapter-local legacy sequence reread exists for migration of
trusted previously persisted records; do not use it for new ordinary flows.

See [the full messaging guide](../docs/messaging.md) for scope, routing,
deduplication, explicit settlement and existing client-cache lifetime limitations.


## Outgoing message lifetime

Optional `MessagingEntry<T>.TimeToLive` maps to the outgoing Service Bus
message; null leaves the SDK header unset. Explicit durations from 1 to
4,294,967,295 milliseconds are supported, with fractional milliseconds
rounded downward and out-of-range requests rejected. The actual queue or
subscription may shorten retention. Scheduled expiry starts at the
documented enqueue time, not the schedule submission. Stable envelope
identity, body, type and existing sequential send behavior are retained.
See [shared lifetime semantics](../docs/messaging.md#optional-outgoing-envelope-lifetime).
