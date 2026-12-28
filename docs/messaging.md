# Messaging, brokers and delivery semantics

Use this guide with the [review baseline](README.md#evidence-baseline), [rich-domain guidance](domain-data-access.md) and [security model](security-and-tokens.md). Niobium provides typed transport and event adapters. It does not make every application workflow transactional, authorized or exactly-once.

## Responsibilities and registration

A command requests work; an event describes a fact. Keep their stable wire contracts in the consumer's Contracts layer, business transitions in domains, orchestration in flows, and Azure bindings/transport in the host and adapter. Names such as `IssueInvoiceCommand`, `NotifyCommand` and `OrderCreatedEvent` reflect this convention; the broker does not enforce semantic correctness from the suffix.

[Platform AddMessaging](../Niobium.Platform.ServiceBus/DependencyModule.cs) composes the framework messaging services and Service Bus adapter. The [adapter module](../Niobium.Messaging.ServiceBus/DependencyModule.cs) registers `IMessagingBroker<T>` for classes implementing `IDomainEvent`. `AddMessagingBroker<T>` allows a particular contract to use its own `ServiceBusOptions`, as Store does for invoice and notification destinations.

The per-type registration constructs a fresh options object. Do not assume an omitted per-type setting automatically inherits the global options instance. Resolve and test the actual broker with its intended destination and transport settings.

**Development mode can mean no delivery.** The platform host overload passes development detection into `testMode`. [DevelopmentMessagingBroker](../Niobium.Messaging/DevelopmentMessagingBroker.cs) logs enqueued messages and returns empty receive/peek results; it is not a durable in-memory queue. Its full serialized-message logging also deserves a sensitive-data review. Verify that a test exercises the real transport before treating successful enqueue as evidence of Service Bus delivery.

## Dapr HTTP queues

<a id="rule-dapr"></a>

<!-- rule:dapr -->
Use the shared publisher and scoped handler on a private loopback channel. Configure exact publisher app and component pairs, restrict real writers independently and return success only after completed work. Reconcile uncertain publication and callback redelivery.
<!-- /rule -->

Use [Niobium.Messaging.Dapr](../Niobium.Messaging.Dapr/README.md) for typed publication to a loopback sidecar and a single ASP.NET Core queue subscription. The [publisher](../Niobium.Messaging.Dapr/DependencyModule.cs) sends the JSON contract directly. The [receiver](../Niobium.Messaging.Dapr/DaprQueueEndpoints.cs) reads Dapr's CloudEvent and awaits a scoped handler before signalling success. This callback model has no peek, manual dequeue or disposal-based settlement. Application code uses `IMessagePublisher<T>` and `IMessageHandler<T>` from Niobium.Messaging. Dapr host setup still selects the component, name and authorized producer pairs. Replace the former Dapr-named consumer interfaces during package adoption (a source-breaking change); the host-specific registration methods remain. Service Bus implements typed publication through `BrokerMessagePublisher<T>` for `IDomainEvent` messages with a supplied stable event ID. This is not an automatic conversion of callback handling into manual receive.

The queue name defaults to the lowercase contract name. The local subscription names its own component, while the event carries the publisher's component. Restrict queue writers to trusted producers. Check business authorization in the handler. Preserve a stable application ID separately from Dapr's event ID and reconcile ambiguous writes before any new attempt. See the [contract tests](../tests/Niobium.Platform.Tests/DaprQueueTests.cs) for routing, redirects, lost acknowledgements and failure outcomes.

## Queue names and message shape

[ServiceBusQueueBroker<T>](../Niobium.Messaging.ServiceBus/ServiceBusQueueBroker.cs) derives a queue name from the lowercase CLR type name. Generic types use the lowercase name without the backtick, followed by lowercase argument names separated by hyphens. A per-type options object changes the namespace, not this naming rule.

Renaming a contract type can change its queue. Treat that as an infrastructure and compatibility migration. The inspected consumers bind to names such as `notifycommand` and `issueinvoicecommand`; provision queues and sender/receiver permissions consistently.

### Confirmed routing convention

<a id="rule-messaging"></a>

<!-- rule:messaging -->
Use contract-derived queue names for ordinary typed delivery and separate explicit routes for independent consumers. Bind producer trust and transport ID to durable work. Test duplicate delivery, partial sends and recovery. A forwarded token still requires validation.
<!-- /rule -->

For normal typed queues, use the broker's contract derived name. Match that name
in the producer, receiver binding and infrastructure. For example,
`NotifyCommand` uses `notifycommand`, and `IssueInvoiceCommand` uses
`issueinvoicecommand`. Preserve the queue name when evolving a wire contract.
[Notification binding](https://github.com/niobium-nz/Niobium.Notification/blob/8b110c03cb2ffd237adc07a2ee22038f199495c0/src/Niobium.Notification.Server/NotifyCommandConsumer.cs)
· [Invoicing binding](https://github.com/niobium-nz/Niobium.Invoicing/blob/13f05b1a7df232e363d1649bdd4f3deb5f3c5333/src/Niobium.Invoicing.Server/IssueInvoiceCommandConsumer.cs)

When a fact needs to reach independent consumers, configure each routed
destination explicitly. The route specifies its namespace, queue and intended
consumer. Give independent consumers their own delivery paths and preserve
stable message IDs across retries. Keep the generic typed contract and its
default queue available to existing callers during rollout. A queue shared by
multiple readers distributes work among them, so it cannot deliver a copy of
each event to each reader.

At Notification release `8b110c03cb2ffd237adc07a2ee22038f199495c0`, the typed
broker publishes `NotificationDeliveryEvent` to `notificationdeliveryevent`.
For a separate Invoicing receipt destination, the application must
select an explicit queue and send a copy of the existing event. Verify the
consumer's actual routing and deployed bindings independently. The current `ServiceBusOptions` configures
the namespace and transport. The typed broker still derives the queue name.
Scope producer and receiver grants to the routed queue and have the receiving
service check correlation from the event body.
[Notification receipt contract](https://github.com/niobium-nz/Niobium.Notification/blob/8b110c03cb2ffd237adc07a2ee22038f199495c0/docs/provider-delivery-receipts.md#consumer-contract)

The outbound envelope has:

| Field | Current behavior |
| --- | --- |
| Body | `MessagingEntry.Body`, carrying the serialized command/event rather than a JSON wrapper containing the whole entry |
| `ContentType` | Exactly `application/json` |
| `MessageId` | `MessagingEntry<T>.ID`, initialized to a new GUID string when the entry is constructed; the broker generates another GUID only if that entry ID is blank at send time |
| Application `Content-Type` property | Optional entry type metadata, distinct from the Service Bus content type |
| Application `Authorization` property | An available authenticator access token as Bearer metadata; absence is allowed |
| `ScheduledEnqueueTime` | The entry's optional `Schedule` value |

Enqueue of an enumerable sends messages one by one. It is not an atomic send batch. Earlier messages can be accepted before a later send fails or the caller loses the acknowledgement.

### Business IDs, body IDs and envelope IDs

A **business-operation ID** identifies the logical work and must be persisted or reconstructible across retries. The **body ID**, such as `command.ID`, is a field in the serialized command. The **envelope MessageId** is the transport identity taken from `MessagingEntry<T>.ID`. These values can deliberately agree, but the framework does not automatically synchronize them.

[MessagingEntry<T>](../Niobium.Messaging/MessagingEntry.cs) initializes its ID independently. Setting `Value = command` serializes the command but does not copy `command.ID` to the entry ID. Reconstructing `new MessagingEntry<NotifyCommand> { Value = command }` on each attempt therefore creates different envelope IDs even when the command's body ID is unchanged.

For a producer whose stable command ID is also the intended transport identity, assign both explicitly:

```csharp
using Niobium.Messaging;
using Niobium.Notification;

// command is an already validated NotifyCommand; broker is IMessagingBroker<NotifyCommand>.
// Persist or reconstruct command.ID for the same logical operation across attempts.
ArgumentException.ThrowIfNullOrWhiteSpace(command.ID);
MessagingEntry<NotifyCommand> entry = new()
{
    ID = command.ID,
    Value = command
};
await broker.EnqueueAsync(entry, cancellationToken);
```

This fragment uses the [single-entry enqueue extension](../Niobium.Messaging/IMessagingBrokerExtensions.cs). It does not generate an ID on retry or establish a complete producer/outbox implementation. When one operation emits multiple distinct messages, define a stable identity for each message rather than reusing one operation ID indiscriminately.

[Service Bus duplicate detection](https://learn.microsoft.com/en-us/azure/service-bus-messaging/duplicate-detection) uses the envelope `MessageId` rather than an ID inside the JSON body; partitioning also affects its uniqueness rule. Setting a stable envelope ID does not enable duplicate detection, define its retention window or give the consumer an inbox/idempotency policy. The scheduled-recovery caveat below still applies.

## Optional outgoing envelope lifetime

[Niobium #58](https://github.com/niobium-nz/Niobium/issues/58) adds the
provider-neutral optional `MessagingEntry<T>.TimeToLive` send instruction.
A null value leaves the provider default unchanged; zero or negative values
are rejected. An explicit duration must be supported by the chosen adapter
or refused before that item is sent. This does not change the command body,
queue name, stable envelope ID or existing method signatures.

| Transport or operation | Lifetime behavior |
| --- | --- |
| Service Bus | Maps explicit relative lifetime to the outgoing SDK envelope. Supports 1 through 4,294,967,295 milliseconds, rounds positive fractional milliseconds downward, and rejects durations outside that range before sender acquisition for that item. The entity's configured TTL can shorten retention. |
| Development logging broker | No actual delivery or retention guarantee. Explicit lifetime is refused before logging that item rather than claiming support. Omitted lifetime retains the existing development behavior. |
| Dapr `IMessagePublisher<T>` | This body-only publication interface does not accept an outgoing envelope lifetime. No equivalent guarantee is added by this change. |
| Receive / peek | Does not copy transport retention into a new outbound lifetime instruction. Republish deliberately if the application contract permits it. |

Service Bus's [expiration documentation](https://learn.microsoft.com/azure/service-bus-messaging/message-expiration)
defines relative TTL from actual enqueue time; a scheduled message starts
its lifetime when it becomes enqueued, not when the producer submits the
schedule. The adapter preserves scheduling and lets the service apply its
entity policy. The supported AMQP header is millisecond-based; choosing a
conservative finite envelope range avoids depending on the pinned SDK's
overflow/absolute-expiry conversion. These are the documented provider
semantics, not a new live queue qualification.

The existing broker sends entries sequentially, not as an atomic batch.
A later invalid lifetime, cancellation or send failure does not undo
earlier accepted sends. The framework does not retry the whole sequence.
SDK retries retain the same submitted envelope and requested lifetime; a
new application enqueue may use a newly calculated lifetime but should
retain its business/operation identity where appropriate.

A caller with an absolute business deadline must calculate remaining
validity before enqueue and reject expired work. Relative transport
lifetime does not renew that business deadline, prove delivery, retract
an already accepted or locked message, stop an in-flight downstream
operation, or delete durable/provider copies. Scheduled or retried work
still requires the consumer's independent validity decisions. See
[Identity #43](https://github.com/niobium-nz/Niobium.Identity/issues/43)
for the separate adoption and [the lower-priority Notification deadline
follow-up](https://github.com/niobium-nz/Niobium/issues/58#issuecomment-8143533807).
No Identity-specific duration, delivery policy or provider retry change is
introduced here.

## The two parsing APIs are different

Two similarly named extensions have different contracts:

| Extension | Behavior |
| --- | --- |
| [`Niobium.Platform.ServiceBus`: `TryParse(out T, out rawbody)`](../Niobium.Platform.ServiceBus/ServiceBusReceivedMessageExtensions.cs) | Requires exact `application/json`, reads direct JSON and returns the request. It does not validate a principal or copy the envelope ID into the command. Its deserialization call is not enclosed by a catch in this helper. |
| [`Niobium.Messaging.ServiceBus`: `TryParse(out MessagingEntry<T>)`](../Niobium.Messaging.ServiceBus/ServiceBusReceivedMessageExtensions.cs) | Reads optional CLR type metadata, parses an entry, copies envelope ID/time into the entry and its value, and catches parsing failures to return false. |

Select the overload deliberately and test the actual serialization path. A method named `TryParse` is not a promise that all malformed inputs become false in every overload. Content type matching is exact; `application/json; charset=utf-8` is not accepted by these checks.

Do not treat optional type metadata or deserialized tenant/user fields as proof of authority. Keep producer contracts controlled and validate the application request after parsing. Notification's durable consumer explicitly copies `message.MessageId` into `NotifyCommand.ID` because the direct-body parser does not do so.

## Broker authentication versus command authorization

[AuthenticationBasedQueueFactory](../Niobium.Messaging.ServiceBus/AuthenticationBasedQueueFactory.cs) uses `DefaultAzureCredential` when a namespace is configured. Without one, it selects an access-token entitlement and requests a queue SAS. See [resource access](resource-access.md#service-bus-grants) for signing keys and permissions.

A server credential authorizes a process to send or receive from a queue. It does not authorize every tenant or user named inside a body. Each command boundary must choose and document one of these models:

**Trusted private command.** Only explicitly trusted producers can send. The consumer treats their payload as a privileged request and still validates business invariants. Invoicing's `IssueInvoiceCommandConsumer` is such a path; it does not parse an end-user principal. Restrict send rights accordingly and do not issue untrusted customers a SAS for that queue.

**Delegated user command.** The consumer validates the forwarded token, issuer/audience, tenant/user binding and operation permissions itself. The platform extensions offer principal/claim parsing helpers, but ordinary body parsing does not invoke them. Tokens can expire while delayed or redelivered; design that failure policy rather than silently trusting stale token contents.

The producer broker can attach an available access token, but it tolerates an unavailable authenticator. Never infer that every message carries a user token. For a durable workflow that continues after the original user's token expires, define the original authorization decision, subsequent worker authority and revocation policy explicitly.

## Acknowledgement and failure paths

<a id="rule-settlement"></a>

<!-- rule:settlement -->
Resolve IManualMessagingReceiver for manual receive. Acknowledge each item only after durable success and release every delivery handle. Disposal cannot settle it. Reconcile uncertain acknowledgements by stable identity and test Functions trigger settlement separately.
<!-- /rule -->

Manual receive is a separate optional capability. The previous
IMessagingBroker.DequeueAsync APIs are removed because a received entry used to
complete on disposal, including while a handler exception unwound. This is a
source-breaking migration. Resolve IManualMessagingReceiver<T> instead:

```csharp
await using MessageDelivery<OrderReady>? delivery = await receiver.ReceiveAsync(cancellationToken: token);
if (delivery != null)
{
    await processor.ProcessAsync(delivery.Entry.Value, token);
    await delivery.AcknowledgeAsync(token);
}
```

The delivery's detached entry and wrapper have no disposal-based completion callback.
For batches, ReceiveAsync(limit, ...) returns individual delivery handles; acknowledge
each deliberately after its durable success. If processing throws or is canceled,
leave that message unsettled; Service Bus can redeliver after lock expiry.
Cancellation, lock expiry and missing acknowledgement responses may make the
outcome uncertain. Do not retry on the closed handle; design stable-ID deduplication.
The API does not promise lock renewal, immediate abandon or explicit dead-letter
mutation. Development mode returns no deliveries.

Functions-triggered consumers use the binding/runtime's settlement path, not the manual receiver API. Their behavior also differs: Invoicing throws on parse/validation failure; Notification's inspected notify consumer logs and returns for those failures. A normal return may permit completion under the binding's configuration. Specify whether invalid input should be dropped, dead-lettered or retried; logging alone is not a delivery policy. Do not log raw tokens, full private payloads or recipient data to make failures diagnosable.

## Optional dead-letter inspection

<a id="rule-dead-letters"></a>

<!-- rule:dead-letters -->
Bind inspection to one authorized logical destination. Keep scan continuations separate from exact evidence references. Verify scope, identity and content before any repair decision. Inspection is read-only and cannot authorize replay.
<!-- /rule -->

Use `IDeadLetterInspector` from Niobium.Messaging for a read-only, explicitly
configured logical destination. The Service Bus host supplies the already
authorized client, exact namespace, queue and logical destination alias at
composition. Application code checks the requested logical destination against
the inspector before inspection and never accepts a user-selected provider
connection. An opaque continuation binds to the logical destination and native
source; it is a scan position, not an access credential or signed authority.
Persist it unchanged; an empty page returns the same continuation and ends the
current bounded observation, not a permanent empty-queue assertion. Recreated
queues require an intentional new scan. Body/ID/reason data are untrusted raw
evidence, not authority. Oversized bodies are omitted and marked with original
length; a caller must not parse them as empty messages. The Service Bus adapter
limits the page to its existing 50 messages and 20-second deadline; other adapters
must advertise their genuine inspection limits and semantics.

For repair custody, optional IDeadLetterEvidenceReader can re-peek one exact
record using the persisted EvidenceReference from DeadLetterMessage. References
are distinct from page continuations and source-bound. If the selected row no
longer exists and a later message is observed, return null, not the later row.
The consumer must still compare the recorded body digest, message ID digest,
logical scope and current authorization before doing anything consequential.
The adapter-local ReadLegacyEvidenceAsync maps an existing trusted native
sequence to a verified neutral record; the original native inspector remains
available only for existing custody/migration at the composition boundary. The neutral inspection capability does not settle, abandon,
delete or replay anything. Dapr does not currently register it.

## Domain events are not a transactional outbox

[`EnableExternalEvent`](../Niobium.Messaging/DependencyModule.cs) registers an [EventMessagingBroker](../Niobium.Messaging/EventMessagingBroker.cs). It forwards eligible internally sourced events targeted externally. The domain's persistence and later event dispatch remain separate operations.

The current event adapter constructs `new MessagingEntry<TEvent> { Value = e }` without assigning the envelope ID. Re-dispatching the same event therefore does not preserve its transport identity automatically, even if `e.ID` is stable. `EnableExternalEvent` is not an identity-preserving retry guarantee. Changing that adapter's identity semantics requires separate runtime work and compatibility tests; this guide only documents the behavior.

A successful database write followed by a failed enqueue is a possible partial outcome. Conversely, an ambiguous send can have reached the broker before the producer retries. Design recovery, deduplication and state reconciliation for these boundaries. Neither `SaveAsync(force: true)` nor repeating a send is a substitute for a concurrency/idempotency protocol.

## Notification's durable pattern

[DurableNotificationFlow](https://github.com/niobium-nz/Niobium.Notification/blob/8b110c03cb2ffd237adc07a2ee22038f199495c0/src/Niobium.Notification.Core/Delivery/DurableNotificationFlow.cs) provides a concrete consumer-specific design:

1. Require stable message identity and tenant; address a submission domain using tenant and a hash of the ID.
2. Fingerprint the request and freeze the rendered provider payload for a new submission.
3. Ask the domain to prepare an attempt; it can suppress, wait or permit submission.
4. Enqueue a scheduled recovery wake **before** calling the irreversible provider operation.
5. Submit with a stable provider idempotency key and attempt deadline, then record the outcome through the domain.

At the Notification receipt release, every valid queued `NotifyCommand` uses
durable submission for every tenant. The Notification service owns its retry
and suppression rules. [Notification consumer at the receipt release](https://github.com/niobium-nz/Niobium.Notification/blob/8b110c03cb2ffd237adc07a2ee22038f199495c0/src/Niobium.Notification.Server/NotifyCommandConsumer.cs)

A recovery wake can reuse the same ID as the original request. Broker duplicate-detection settings/windows must be compatible with that recovery design. Provider idempotency retention, ambiguous responses, lease ownership, deadlines and storage ETags also need tests. Do not call the system globally exactly-once merely because one provider supports an idempotency key.

Notification separately disables automatic redirects and removes HTTP resilience retries for its durable provider client. Its flow owns those attempts. See [HTTP client configuration](http-clients.md); disabling redirects alone does not disable retries.

## Tests before adoption

Test direct JSON and entry parsing, missing/malformed type metadata, envelope/body ID differences, same ID with changed content, duplicate and concurrent delivery, send-success/response-loss, consumer failure before/after persistence, token expiry, unauthorized producers, and scheduling under actual duplicate-detection settings.

For producer retry tests, construct separate entries for the same logical command and assert that both envelope IDs equal the intended stable command ID when assigned explicitly. Contrast this with the default entry initialization and current event-adapter path; a stable body ID alone must not be mistaken for stable transport identity. These are recommended regression cases, not tests executed by this documentation.

Test identical queue names in different namespaces and principals in the same process. The historical reviewed adapter used static sender/receiver caches keyed only by queue name, with nonconcurrent dictionaries. Current source instead uses the [per-host configured connection and operation-owned delegated clients](#azure-service-bus-client-lifetime-and-delegated-authority) described below. Verify the actually resolved package and deployed namespace/identity rather than inferring correctness from changed options.

For each new queue, record producer/consumer ownership, trust model, schema/version, queue name, namespace, stable ID rule, retry/dead-letter behavior, reconciliation procedure and observable non-sensitive correlation fields. Use the [security checklist](security-review-checklist.md) to plan the corresponding negative tests.


### Azure Service Bus client lifetime and delegated authority

Per-host messaging registration also isolates real provider clients. The
configured workload identity cache belongs to the service provider, keyed by
namespace, identity selection and effective transport/retry configuration.
Senders and receivers belong to that configured connection, not a process-global
queue-name cache. Shutdown closes the host-owned clients after processing stops.

A delegated acquisition re-evaluates permissions from the authenticator's
available claims and calls resource-token retrieval for that operation. The
authenticator may reuse an unexpired cached signature or valid access JWT;
a new issuer request or current server-side revocation check is not guaranteed.
Its client/link is never retained in the configured-host cache. Send and peek release their operation-owned clients on completion. A
receive transfers ownership to its delivery handle(s); acknowledge or dispose
every handle, including failures, so the last handle releases the batch. Cleanup
never implicitly settles a delivery and does not authorize replay. Existing
native dead-letter inspection uses its own explicitly authorized provider client.

The synthetic tests verify separate actual DI hosts, concurrent same-host link
reuse, namespace/options selection, delegated permission/token re-acquisition,
and once-only release. Azure hosted behavior remains a separate TEST acceptance
gate; tests make no live Azure calls.
