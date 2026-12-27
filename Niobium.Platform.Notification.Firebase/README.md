# Niobium.Platform.Notification.Firebase

Niobium.Platform.Notification.Firebase provides a Firebase Cloud Messaging (FCM) push notification channel implementation for the Niobium notification framework. It enables .NET applications to send push notifications to Android devices using Google's secure FCM infrastructure, supporting both data and notification payloads.

## What is this project about?

- Implements an FCM push notification channel for Niobium.Platform.Notification.
- Supports both notification and data payloads for Android devices.
- Handles OAuth2 authentication with Google using service account credentials.
- Provides abstractions for credentials, notification payloads, and channel configuration.
- Designed for extensibility and integration with Niobium's notification infrastructure.

## Getting Started

### 1. Install the NuGet Package

Add the package to your .NET project:
```
dotnet add package Niobium.Platform.Notification.Firebase
```

### 2. Register the Firebase Push Notification Channel

In your DI setup, register your implementation of the Firebase push notification channel:

```csharp
using Niobium.Platform.Notification;
using Niobium.Platform.Notification.Firebase;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddPlatformNotification();
services.AddTransient<INotificationChannel, MyFirebasePushNotificationChannel>();
```

> Replace `MyFirebasePushNotificationChannel` with your own implementation that provides credentials and message formatting.

### 3. Implement the channel

Supply the base constructor's channel repository and cache dependencies. Implement `GetCredentialAsync` using a trusted Google credential and `GetMessageAsync` returning a `ProjectScopeFirebaseMessage` for the selected project. Verify the project, recipient mapping and application-specific cache boundary.

### 4. Send push notifications

```csharp
// Supply the selected user's NotificationContext and template parameters.
var result = await notifications.SendAsync(brand, user, context, templateID, parameters);
```

Inject `Niobium.Platform.Notification.INotificationService` as `notifications`. Verify the channel kind and level. Provider submission cannot prove handset delivery.

### 5. Notification and Data Payloads

- For notification payloads, set the `Notification` property in `FirebaseMessage`.
- For data payloads, set the `Data` property in `FirebaseMessage`.

## How Niobium.Platform.Notification.Firebase is Consumed

Consumer projects use Niobium.Platform.Notification.Firebase to:

- Register and use Firebase push notification channels via DI.
- Send transactional and workflow push notifications to Android devices.
- Integrate FCM delivery into multi-channel notification workflows.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
