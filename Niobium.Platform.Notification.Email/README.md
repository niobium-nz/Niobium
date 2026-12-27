# Niobium.Platform.Notification.Email

Niobium.Platform.Notification.Email provides abstractions, clients, and helpers for sending email notifications in .NET applications. It supports both development and production scenarios, enabling easy integration of email delivery into business workflows.

## What is this project about?
- Implements generic and development email notification clients.
- Defines abstractions for email address and notification sending.
- Used by Niobium.* and consumer projects to standardize and simplify email notification delivery.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:

```
dotnet add package Niobium.Platform.Notification.Email
```

### 2. Choose the client

Use a concrete provider such as `Niobium.Platform.Notification.Email.Resend` or implement `GenericEmailNotificationClient.SendCoreAsync` in a derived class. Use the following registration only with synthetic development data.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Niobium.Platform.Notification.Email;

builder.Services.AddTransient<IEmailNotificationClient, DevelopmentEmailNotificationClient>();
```

The development client performs no delivery and can log recipient details and message content in debug builds.

### 3. Submit an email

```csharp
// Inject IEmailNotificationClient as emailClient.
var from = new EmailAddress { DisplayName = "Sender", Address = "sender@example.com" };
bool accepted = await emailClient.SendAsync(from, new[] { "recipient@example.com" },
    "Subject", "Body HTML", cancellationToken);
```

Interpret the result according to the configured provider. Handle lost responses separately from definitive rejection.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
