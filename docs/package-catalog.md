# Package catalog

Use this page to locate an API by task. Each package link opens its NuGet README. The [project inventory](development/project-inventory.md) shows project references. Check [resolved package versions](package-upgrades.md) before adopting an API. A project README is part of package contents and can select a release on merge.

## Framework and hosts

| Task | Packages | Implementation guide |
| --- | --- | --- |
| Define domains, events, validation and serialization | [Abstractions](../Niobium.Abstractions/README.md), [Helper](../Niobium.Helper/README.md) | [Model contracts](model-contracts.md), [domains](domain-data-access.md) |
| Compose an ASP.NET Core or Functions host | [Platform](../Niobium.Platform/README.md), [Functions](../Niobium.Platform.Functions/README.md) | [Registration](architecture-and-conventions.md), [container defaults](container-hosting.md) |
| Persist rows and handle write uncertainty | [Table adapter](../Niobium.Database.StorageTable/README.md), [Table host](../Niobium.Platform.StorageTable/README.md) | [Domain persistence](domain-data-access.md), [client lifetimes](storage-client-lifetimes.md) |
| Store or grant access to files | [File](../Niobium.File/README.md), [Blob adapter](../Niobium.File.Blob/README.md), [Blob host](../Niobium.Platform.Blob/README.md) | [Blob operations](files-and-blob-storage.md), [resource grants](resource-access.md) |
| Publish or consume messages | [Messaging](../Niobium.Messaging/README.md), [Dapr](../Niobium.Messaging.Dapr/README.md), [Service Bus adapter](../Niobium.Messaging.ServiceBus/README.md), [Service Bus host](../Niobium.Platform.ServiceBus/README.md) | [Routing and delivery](messaging.md) |

## Identity and clients

| Task | Packages | Implementation guide |
| --- | --- | --- |
| Exchange assertions and authorize endpoints | [Identity contracts](../Niobium.Identity/README.md), [Platform Identity](../Niobium.Platform.Identity/README.md) | [Exchange](rfc8693-exchange.md), [authorization](security-and-tokens.md) |
| Authenticate from a client | [Channel Identity](../Niobium.Channel.Identity/README.md), [Blazor Identity](../Niobium.Channel.Identity.Blazor/README.md) | [Verified email and PIN](rfc8693-exchange.md#host-and-client-migration) |
| Read or register a profile | [Profile](../Niobium.Profile/README.md), [Channel Profile](../Niobium.Channel.Profile/README.md), [Platform Profile](../Niobium.Platform.Profile/README.md) | [Profile authority](profile-and-role-provisioning.md) |

### Channel and Blazor views

<a id="rule-channel"></a>

<!-- rule:channel -->
Use Channel services and view models for presentation. Register browser services on the client and let the backend enforce authorization. Verify initialization, refresh subscriptions and disposal when views change.
<!-- /rule -->

[Channel](../Niobium.Channel/README.md) supplies view models and services. [Blazor](../Niobium.Channel.Blazor/README.md) adds navigation and browser support. [Fluent](../Niobium.Channel.Blazor.Fluent/README.md) renders views using the supplied view model. Check refresh and disposal across navigation. The browser identity registration is designed for a single browser session.

### Speech, device commands and external services

<a id="rule-integrations"></a>

<!-- rule:integrations -->
Select each adapter in the owning host. Keep provider credentials private. Verify the actual options, environment overrides and attempt behavior before issuing external requests. Visitor risk scores and device submission responses cannot prove identity or execution.
<!-- /rule -->

- Use [Channel Speech](../Niobium.Channel.Speech/README.md) with [Blazor speech](../Niobium.Channel.Speech.Blazor/README.md) for recognition. [Platform Speech](../Niobium.Platform.Speech/README.md) owns transcription grants.
- [Device](../Niobium.Device/README.md) defines `IIoTCommander`. Review [IoT Hub](../Niobium.Device.IoTHub/README.md) direct-method retries and queue-full behavior before issuing commands.
- [reCAPTCHA](../Niobium.Platform.Captcha.ReCaptcha/README.md) assesses visitor risk. Check the bypass settings and actual hostname mapping. [OpenAI](../Niobium.Platform.OpenAI/README.md) requires a trusted endpoint and a private credential. Filter sensitive inputs at the application boundary.

## Payments

<a id="rule-payments"></a>

<!-- rule:payments -->
Keep financial contracts stable. Choose the processor and tenant configuration explicitly, install the payment middleware and verify provider callback authority. Reconcile ambiguous payment results before retrying a charge.
<!-- /rule -->

[Finance](../Niobium.Finance/README.md) owns charge and transaction shapes. [Platform Finance](../Niobium.Platform.Finance/README.md) registers payment services and middleware. [Stripe](../Niobium.Platform.Finance.Stripe/README.md) supplies a processor selected at composition. Test actual tenant selection, provider response mapping, duplicate callbacks and uncertain outcomes before adoption.

## Notifications

<a id="rule-notifications"></a>

<!-- rule:notifications -->
Use the shared channel contract for templated dispatch and the simple email client for basic sends. Select the adapter explicitly, protect recipient data and test retry ownership. Reconcile ambiguous submissions independently from recipient delivery.
<!-- /rule -->

Select [notification channels](../Niobium.Platform.Notification/README.md) for template-based dispatch. [Apple](../Niobium.Platform.Notification.Apple/README.md) and [Firebase](../Niobium.Platform.Notification.Firebase/README.md) require concrete push channel implementations. [SendGrid](../Niobium.Platform.Notification.Email.SendGrid/README.md) has a separate transport and templated channel. [Simple email](../Niobium.Platform.Notification.Email/README.md) uses `IEmailNotificationClient` with a provider such as [Resend](../Niobium.Platform.Notification.Email.Resend/README.md). Check [HTTP retries](http-clients.md) and the [Notification application example](consumer-patterns.md#notification-file-backed-rendering-and-explicit-attempt-ownership).

## Social channels

[Social capabilities](../Niobium.SNS/README.md) cover [Facebook Pages](../Niobium.SNS.Facebook/README.md) and [WAHA](../Niobium.WhatsApp.Waha/README.md). [ScrapeCreators](../Niobium.Facebook.ScrapeCreators/README.md) remains a standalone integration. Follow [provider selection and role isolation](social-adapters.md).
