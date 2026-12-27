# Niobium.Platform.Notification.Email.Resend

Niobium.Platform.Notification.Email.Resend provides an implementation of the IEmailNotificationClient for sending emails via the Resend transactional email service. It submits HTML messages through the Resend API.

## What is this project about?
- Implements ResendEmailNotificationClient for integration with the Resend email delivery platform.
- Provides configuration options for Resend API keys and sender details.
- Includes a DI dependency module for easy registration in .NET applications.
- Used by Niobium.* and consumer projects to enable production-grade email delivery with Resend.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:

```
dotnet add package Niobium.Platform.Notification.Email.Resend
```

### 2. Configure the client

```csharp
using Niobium.Platform.Notification.Email.Resend;

builder.AddNotification();
```

The host overload binds `ResendServiceOptions` and selects the development client in development. Set `GlobalAPIKey` or configure `DomainScopedAPIKeys` in private server configuration. The adapter looks up the normalized sender domain first, then falls back to the global key. The service collection overload `services.AddNotification(configure)` registers the provider directly.

### 3. Submit an email

```csharp
using Niobium.Platform.Notification.Email;

// Inject IEmailNotificationClient as emailClient.
var from = new EmailAddress { DisplayName = "Sender", Address = "sender@example.com" };
bool accepted = await emailClient.SendAsync(from, new[] { "recipient@example.com" },
    "Subject", "Body HTML", cancellationToken);
```

The provider client registers standard HTTP resilience and logs the success response body. Review retry ownership and logging before sending sensitive or durable work. Successful submission alone cannot establish delivery. See [HTTP policy](https://github.com/niobium-nz/Niobium/blob/main/docs/http-clients.md).

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
