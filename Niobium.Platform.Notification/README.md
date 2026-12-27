# Niobium.Platform.Notification

Niobium.Platform.Notification provides a unified abstraction and infrastructure for sending notifications (email, SMS, push, etc.) in .NET applications. It supports multiple notification channels, templates, and providers, enabling scalable and extensible notification workflows for business and platform scenarios.

## What is this project about?
- Defines interfaces and base types for notification channels and services (email, SMS, push, etc.).
- Implements channel repositories, notification context, and template management.
- Defines neutral contracts and shared channel behavior. Vendor integrations belong to separately referenced adapters.
- Includes a DI dependency module for easy registration and extension.
- Used by Niobium.* and consumer projects to standardize and extend notification delivery.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:

```
dotnet add package Niobium.Platform.Notification
```

### 2. Register shared services and a channel

```csharp
using Microsoft.Extensions.DependencyInjection;
using Niobium.Platform.Notification;

builder.Services.AddPlatformNotification();
builder.Services.AddTransient<INotificationChannel, MyNotificationChannel>();
```

Supply a concrete channel implementation and its dependencies. The built-in channel repository uses `IQueryableRepository<OpenID>`. Register providers separately.

### 3. Dispatch a template

```csharp
// Inject Niobium.Platform.Notification.INotificationService as notifications.
var result = await notifications.SendAsync(brand, user, context, templateID, parameters);
```

The service evaluates channels by level. Check the operation result and distinguish successful submission from recipient delivery. Use the separate `IEmailNotificationClient` contract for simple email. For templated SendGrid requests, select `Niobium.Platform.Notification.Email.SendGrid` at composition.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
