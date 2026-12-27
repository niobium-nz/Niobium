# Niobium.Platform.ServiceBus

Niobium.Platform.ServiceBus provides abstractions, helpers, and DI modules for integrating Azure Service Bus messaging into .NET applications. It enables secure, role-based, and signature-based message publishing and consumption, making it easy for business apps to leverage distributed messaging patterns.

## What is this project about?
- Supplies extension points and dependency modules for Service Bus queue management and message signature issuance.
- Supports role-based entitlements for sending/receiving messages.
- Provides helpers for working with Azure Service Bus messages and principal parsing.
- Used by Niobium.* and consumer projects to standardize and secure Service Bus integration.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:

```
dotnet add package Niobium.Platform.ServiceBus
```

### 2. Register the broker

```csharp
using Niobium.Platform.ServiceBus;

builder.Services.AddMessaging(options: options =>
    options.FullyQualifiedNamespace = "example.servicebus.windows.net");
```

Inject `IMessagePublisher<T>` for typed sends or `IMessagingBroker<T>` for entry-based sends and scheduling. The host overload `builder.AddMessaging()` can select a logging-only broker in development.

### 3. Set the authority boundary

The configured server identity needs the intended data-plane rights. For delegated clients, review `AddServiceBusResourceTokenSupport`, namespace selection and the actual queue rule permissions. A forwarded token requires validation at the consumer. See [routing, settlement and retries](https://github.com/niobium-nz/Niobium/blob/main/docs/messaging.md) and [resource grants](https://github.com/niobium-nz/Niobium/blob/main/docs/resource-access.md).

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
