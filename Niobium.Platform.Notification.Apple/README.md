# Niobium.Platform.Notification.Apple

Niobium.Platform.Notification.Apple provides an Apple Push Notification (APNs) channel implementation for the Niobium notification framework. It enables .NET applications to send push notifications to iOS/macOS devices using Apple's secure APNs infrastructure, supporting both alert and background notifications.

## What is this project about?

- Implements an APNs push notification channel for Niobium.Platform.Notification.
- Supports both alert and background push notifications.
- Handles JWT-based authentication with Apple using ES256 keys.
- Provides abstractions for credentials, notification payloads, and channel configuration.
- Designed for extensibility and integration with Niobium's notification infrastructure.

## Getting Started

### 1. Install the NuGet Package

Add the package to your .NET project:

```
dotnet add package Niobium.Platform.Notification.Apple
```

### 2. Register the Apple Push Notification Channel

In your DI setup, register your implementation of the Apple push notification channel:

```csharp
using Niobium.Platform.Notification;
using Niobium.Platform.Notification.Apple;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddPlatformNotification();
services.AddTransient<INotificationChannel, MyApplePushNotificationChannel>();
```

> Replace `MyApplePushNotificationChannel` with your own implementation that provides credentials and message formatting.

### 3. Implement the channel

Supply the base constructor's channel repository and cache dependencies. Implement `GetCredentialAsync` and `GetMessagesAsync`. Resolve the team ID, key ID and base64 PKCS#8 key from approved private configuration. The current implementation imports the key via Windows CNG and defaults to the APNs sandbox host. Verify platform compatibility, topic and environment before dispatch.

### 4. Send push notifications

```csharp
// Supply the selected user's NotificationContext and template parameters.
var result = await notifications.SendAsync(brand, user, context, templateID, parameters);
```

Inject `Niobium.Platform.Notification.INotificationService` as `notifications`. Verify the channel kind and level. Provider submission cannot prove handset delivery.

### 5. Alert and Background Notifications

- For alert notifications, set `Background = false` and provide a string message.
- For background notifications, set `Background = true` and provide a payload object.

## How Niobium.Platform.Notification.Apple is Consumed

Consumer projects use Niobium.Platform.Notification.Apple to:

- Register and use Apple push notification channels via DI.
- Send transactional and workflow push notifications to iOS/macOS devices.
- Integrate APNs delivery into multi-channel notification workflows.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
