# Niobium.Messaging.Dapr

Publish an object to a private Dapr queue and handle its CloudEvent in an ASP.NET Core service. This adapter supports a single subscription per receiver. The producer and consumer can use different local components for the same queue.

## Producer

Register the typed publisher in the sending host. Supply the local Dapr HTTP port from the host configuration. The default is 3500.

```csharp
using Niobium.Messaging;
using Niobium.Messaging.Dapr;

var queue = new DaprQueue<DispatchPostCommand>("edge-bus");
builder.Services.AddDaprQueuePublisher(queue, builder.Configuration.GetValue("DAPR_HTTP_PORT", 3500));
```

Inject `IMessagePublisher<DispatchPostCommand>` into the producer and await `PublishAsync(command, cancellationToken)`. The adapter sends the command as JSON to the local [Dapr publish API](https://docs.dapr.io/reference/api/pubsub_api/). Dapr wraps it in a [CloudEvent](https://docs.dapr.io/developing-applications/building-blocks/pubsub/pubsub-cloudevents/). Only HTTP 204 confirms publication. A timeout or lost response leaves acceptance uncertain. Reconcile the operation before deciding how to proceed.

Use the lowercase type name for normal routing. For example, `DispatchPostCommand` maps to `dispatchpostcommand`. If a distinct route is required, pass the same explicit queue name as the second constructor argument at both ends. Keep a stable operation ID in the payload. Dapr assigns a separate event ID.

## Receiver

Register a scoped `IMessageHandler<DispatchPostCommand>` before building the app. Map the subscription on the private receiver.

```csharp
builder.Services.AddScoped<IMessageHandler<DispatchPostCommand>, DispatchHandler>();
var app = builder.Build();
app.MapDaprQueue(new DaprQueue<DispatchPostCommand>("dispatcher-bus"),
    publisherAppId: "edge", publisherComponent: "edge-bus");
```

For an explicitly configured recovery publisher, use the additive overload with
one to sixteen exact app ID/component pairs:

```csharp
app.MapDaprQueue(new DaprQueue<DispatchPostCommand>("dispatcher-bus"),
    [new("edge", "edge-bus"), new("dispatcher-recovery", "recovery-bus")]);
```

This still advertises one subscription. The receiver snapshots the pair list at
registration, rejects duplicate or invalid literal names, and matches the pair
exactly (case-sensitive), not each field independently. The original two-string
overload remains unchanged. Both forms only check routing metadata;
restrict actual queue writers with the existing trusted producer grants and
component scopes. Do not use this list as identity authentication.

Discovery at `/dapr/subscribe` advertises the local component. The callback at `/dapr/receive` checks the producer's app ID and component, queue, event shape and JSON object before resolving the handler. Contracts use case-sensitive web JSON names. Declare required fields and validate business invariants in the consumer. Keep the complete callback within 256 KiB and respect the broker's smaller usable payload budget.

Only a successful handler return with a live cancellation token yields `SUCCESS`. Throw on a failed or uncertain operation. Malformed events and handler failures yield `RETRY` when a response can be written. The adapter never acknowledges through disposal. Broker settlement and downstream receipt need independent evidence.

## Deployment boundaries

- Use an isolated loopback app channel. Keep these endpoints off public ingress and untrusted proxies. The loopback check assumes the host does not rewrite remote addresses from untrusted forwarded headers. Restrict local processes, Dapr component scopes and queue grants. Envelope fields check routing and cannot authenticate producers. Authorize destinations separately.
- The publisher disables redirects, proxying and cookies and removes the standard HTTP resilience handler for this client. Do not add another handler that retries writes. Dapr, the queue component and the broker retain their own timeout, retry, lock and dead-letter behavior. Failed callbacks can be redelivered after partial processing. No application retries, deduplication or transactional outbox are provided.
- For [Service Bus queues](https://docs.dapr.io/reference/components-reference/supported-pubsub/setup-azure-servicebus-queues/), provision the Basic queue separately and disable entity management. Assign send and receive access to the respective identities. Configure scaling separately. Verify callback timeouts, lock settings, acknowledgement and redelivery in the deployment.


## Shared application contracts

Import `Niobium.Messaging` and inject `IMessagePublisher<T>` in application
code; implement `IMessageHandler<T>` for a callback. The host still
registers `AddDaprQueuePublisher` and maps its queue. Register one expected
handler for T. The previous Dapr-named publisher and handler interfaces
remain usable during package adoption; new handlers take precedence if both are registered.
Native component/source configuration is intentionally not part of the shared contract.
