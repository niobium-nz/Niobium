# Niobium.Messaging

Niobium.Messaging provides core abstractions and base types for event-driven and message-based communication in the Niobium ecosystem. It defines contracts for domain events, event handlers, and messaging patterns for business applications.

## What is this project about?
- Defines interfaces and base types for domain events, event handlers, and messaging infrastructure.
- Provides shared contracts for Dapr and Service Bus adapters.
- Enables event-driven architecture and decoupled business logic.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:

```
dotnet add package Niobium.Messaging
```

### 2. Use the Abstractions in Your Code
Implement the interfaces and use the base types in your domain and infrastructure code:

```csharp
using Niobium.Messaging;

public class InvoiceIssued : DomainEvent
{
    public Guid Biller { get; set; }
    public long Invoice { get; set; }
}
```

### 3. Integrate with Other Niobium Packages
Inject `IMessagePublisher<T>` for typed publication and implement `IMessageHandler<T>` for callbacks. Manual receive is an optional capability through `IManualMessagingReceiver<T>`. Explicitly acknowledge each successful delivery. Keep a stable ID across attempts and verify the configured adapter’s semantics. See [messaging and delivery](https://github.com/niobium-nz/Niobium/blob/main/docs/messaging.md).

## Optional outgoing lifetime

Set `MessagingEntry<T>.TimeToLive` only to request a positive relative
transport lifetime. Omission preserves the provider's default.
An adapter must map or explicitly refuse an unsupported lifetime.
It is not an absolute business deadline or a received-message retention
instruction. See the [shared lifetime contract](../docs/messaging.md#optional-outgoing-envelope-lifetime)
for compatibility, scheduling and retry limits.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
