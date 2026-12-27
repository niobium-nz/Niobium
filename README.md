# Niobium Platform for .NET

Niobium provides .NET contracts, server and browser integrations, and adapters for services including Azure Tables, Blob Storage, Service Bus and IoT Hub.

- [Choose a package](docs/package-catalog.md) or [find the guide for a task](docs/README.md).
- [Compose a host](docs/architecture-and-conventions.md), [configure HTTP clients](docs/http-clients.md) or [check a package upgrade](docs/package-upgrades.md).
- Read [contributor instructions](AGENTS.md) and [review and release requirements](docs/pr-approval-handoff.md) before changing the framework.

The following examples are independent fragments. Use the actual [resolved versions](docs/package-upgrades.md) and supply trusted host configuration. Identity middleware [populates a principal](docs/security-and-tokens.md#authentication-middleware-is-not-authorization-middleware). Each protected endpoint still needs authorization. [Server credentials and delegated grants](docs/resource-access.md) have different scopes.

---

## Database Support with Azure Storage Table

### NuGet package

```sh
dotnet add package Niobium.Platform.StorageTable
```

### Getting started

```csharp
using Niobium.Platform.StorageTable;

// In server startup. Supply a trusted account endpoint and grant data-plane access.
builder.Services.AddDatabase(options =>
{
    options.FullyQualifiedDomainName = "example.table.core.windows.net";
});
```

The configured server path uses `DefaultAzureCredential`. A delegated client needs an authenticator and a separately authorized grant. Keep any key used for SAS issuance on the server.

```csharp
using Niobium;

public sealed class User
{
    [EntityKey(EntityKeyKind.PartitionKey)]
    public string Tenant { get; set; } = string.Empty;

    [EntityKey(EntityKeyKind.RowKey)]
    public string ID { get; set; } = string.Empty;

    [EntityKey(EntityKeyKind.ETag)]
    public string? ETag { get; set; }

    public string Name { get; set; } = string.Empty;
}
```

For a point read, inject `IRepository<User>` and use `await repository.RetrieveAsync(tenant, userId)` with the exact stored keys after checking ownership. `GetAsync` enumerates or pages results. Use [rich domains and data access](docs/domain-data-access.md) for conditional mutations, ETag readback and recovery after uncertain writes.

---

## Messaging Support with Azure Service Bus

### NuGet package

```sh
dotnet add package Niobium.Platform.ServiceBus
```

### Getting started

See [messaging and delivery](docs/messaging.md) before selecting queue names, credentials, stable message IDs, parsing or acknowledgement behavior. The adapter supports configured-namespace server credentials and a separate resource-token path; development mode can select a logging-only broker.

```csharp
using Niobium.Platform.ServiceBus;

builder.Services.AddMessaging(options: options =>
{
    options.FullyQualifiedNamespace = "example.servicebus.windows.net";
});
```

The service collection overload defaults to real transport. The host builder overload can select logging-only development mode. Verify the actual namespace and data-plane rights.

Use a message contract implementing `IDomainEvent`, a string message ID stable across retries, and `IMessagingBroker<T>`. The [consumer guide](docs/consumer-patterns.md) links concrete `NotifyCommand` and `IssueInvoiceCommand` producers and consumers. A successful send is not proof that an external business action completed, and domain callbacks are not a transactional outbox.

---

## Email Notification via Resend

### NuGet package

```sh
dotnet add package Niobium.Platform.Notification.Email.Resend
```

### Getting started

```csharp
using Niobium.Platform.Notification.Email;
using Niobium.Platform.Notification.Email.Resend;

// In server startup. Read the key from private configuration.
builder.Services.AddNotification(options =>
{
    options.GlobalAPIKey = builder.Configuration["ResendApiKey"]
        ?? throw new InvalidOperationException("Missing Resend configuration.");
});

// In a service with an injected IEmailNotificationClient named sender.
var from = new EmailAddress { Address = "noreply@example.com" };
bool accepted = await sender.SendAsync(from, new[] { "recipient@example.com" },
    "Hello", "<strong>Hi</strong>");
```

This is provider integration, not the Notification application's durable-submission policy. See [Notification's consumer pattern](docs/consumer-patterns.md#notification-file-backed-rendering-and-explicit-attempt-ownership) and [HTTP client configuration](docs/http-clients.md) for attempt ownership, redirects and retries.

---

## Authentication & Authorization

Read [security, authentication and tokens](docs/security-and-tokens.md) before implementation. Niobium distinguishes:

- **ID tokens**, presented to an application for access-token exchange.
- **Application access tokens**, carrying identity, roles and entitlements.
- **Resource tokens**, granting direct backend access within the issued scope.

Service-principal tokens and application-specific invoice-link capabilities are separate credentials. Installing an identity package does not deploy the central identity provider or make every endpoint private.

### Server-side Integration (Azure Functions)

### NuGet package

```sh
dotnet add package Niobium.Platform.Identity
```

Register services with `AddIdentity` and install `UsePlatformIdentity` in the actual host pipeline. [Invoicing's composition](docs/architecture-and-conventions.md#composition-register-services-and-install-middleware) demonstrates the Functions builder and middleware-host pattern. Configure explicit issuer/audience values, trusted ID-token public key and the server-only application signing secret through the approved configuration mechanism. Register the permitted `TokenExchangeClientIds` and exact HTTPS exchange resource. An empty client list denies exchange. Use the [complete configuration matrix](docs/rfc8693-exchange.md#configuration) for application selection and eligibility.

The v5 application exchange accepts form-encoded POST at the configured `/token` path and returns OAuth JSON with `Cache-Control: no-store` and `Pragma: no-cache`. The standalone Identity issuer's `/auth` response still carries its signed assertion in the `Authorization` header; these are separate protocols. Resource-token middleware returns a `StorageSignature` JSON response. See the [v5 exchange and adoption guide](docs/rfc8693-exchange.md) and [security and tokens](docs/security-and-tokens.md) for validation, lifetimes, role handling, browser state and logout concerns.

### Placeholder Functions

Register placeholder Functions routes matching the configured access-token and resource-token paths, accounting for the deployed route prefix and proxy arrangement. For example:

```csharp
public class Placeholder
{
    [Function(nameof(Auth))]
    public IActionResult Auth(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post",
            Route = Niobium.Identity.Constants.DefaultAccessTokenEndpoint)] HttpRequest req)
        => new StatusCodeResult(503);
}
```

The placeholder fails closed if the exchange middleware does not handle the request. Test the actual OAuth JSON token response, no-store policy, unsupported methods and negative authentication cases. Protected business endpoints still need explicit principal, tenant, permission and ownership checks.

### Resource Token Support

[Resource authorization](docs/resource-access.md) documents `AddDatabaseResourceTokenSupport`, `AddBlobResourceTokenSupport` and `AddServiceBusResourceTokenSupport`, their entitlement descriptors, control/issuer responsibilities and credential prerequisites.

Invoicing provides examples of personalized Table grants and ownership-controlled child data. The default Blob issuer grants a container, not a single file. Review the actual scope and known cache/configuration limitations before exposing direct backend access.

---

## Frontend Integration with Blazor WebAssembly

### NuGet package

```sh
dotnet add package Niobium.Channel.Identity.Blazor
```

### Configure in `Program.cs`

Supply public registration values and trusted HTTPS origins from the host configuration. Use `Niobium.Channel` and `Niobium.Channel.Identity.Blazor`. A multi-application host also needs its configured selection header.

```csharp
var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.Services.AddIdentityBlazor(options =>
{
    options.App = registeredApplicationId;
    options.TokenExchangeClientId = publicClientId;
    options.TokenExchangeResource = registeredHttpsResource;
    options.AccessTokenAudience = applicationAudience;
    options.IDTokenHost = identityOrigin;
    options.AccessTokenHost = applicationOrigin;
    options.ResourceTokenHost = applicationOrigin;
});

var app = builder.Build();
await app.Services.InitializeAsync();
await app.RunAsync();
```

### Update `_Imports.razor`

```razor
@using Microsoft.AspNetCore.Authorization
@using Microsoft.AspNetCore.Components.Authorization
@using Niobium.Channel.Identity
@using Niobium.Channel.Identity.Blazor
@attribute [Authorize]
```

### Update `App.razor`

```razor
<CascadingAuthenticationState>
    <Router AppAssembly="@typeof(App).Assembly">
        <Found Context="routeData">
            <AuthorizeRouteView RouteData="@routeData">
                <NotAuthorized>
                    <RedirectToLogin />
                </NotAuthorized>
            </AuthorizeRouteView>
            <FocusOnNavigate RouteData="@routeData" Selector="h1" />
        </Found>
        <NotFound>
            <p>Sorry, nothing found.</p>
        </NotFound>
    </Router>
</CascadingAuthenticationState>
```

<a id="create-login-page-eg-loginrazor"></a>

### Create the login page

For standalone Identity, use the [verified email or PIN clients](docs/rfc8693-exchange.md#host-and-client-migration). Verified email requires the original mailbox, challenge ID and eight ASCII digits. Pass the assertion to `IVerifiedIdentityAuthenticator.CompleteLoginAsync`. The legacy six-digit `EmailLogin` component targets a separate protocol. Keep the login route anonymous and pending credentials in memory only.

Client route visibility does not authorize backend operations. Review [client token state](docs/security-and-tokens.md#client-side-token-state), credential-bearing browser storage and the [security checklist](docs/security-review-checklist.md), including non-remembered login, logout, account switching and SDK-client caches.

---

## License

Released under the [MIT License](LICENSE).
