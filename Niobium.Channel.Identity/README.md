# Niobium.Channel.Identity

Niobium.Channel.Identity provides core identity and authentication services for the Niobium framework. It supplies abstractions, commands, and helpers for secure user authentication, authorization, and identity management in .NET and Blazor applications.

## What is this project about?
- Implements authentication schemes (e.g., Basic, TOTP, OAuth) and login commands for business applications.
- Provides extensible interfaces for authenticators, identity helpers, and login flows.
- Used by consumer projects to enable secure login, user management, and integration with Niobium's event-driven architecture.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET or Blazor project:

```
dotnet add package Niobium.Channel.Identity
```

### 2. Register Services in Dependency Injection
Add Niobium.Channel.Identity to your DI container (typically in `Program.cs`):

```csharp
using Niobium.Channel.Identity;

builder.Services.AddIdentity(options =>
{
    options.App = registeredApplicationId;
    options.IDTokenHost = identityOrigin;
    options.AccessTokenHost = applicationOrigin;
    options.ResourceTokenHost = applicationOrigin;
    options.TokenExchangeClientId = publicClientId;
    options.TokenExchangeResource = registeredHttpsResource;
    options.AccessTokenAudience = applicationAudience;
});
```

Supply the registered application GUID and public settings from the host. Use `IAuthenticator` for a single client's session. Its base implementation has static saved token fields. A multi-user host must isolate state by principal. Use `IVerifiedIdentityAuthenticator.CompleteLoginAsync` after verified assertion acquisition. Keep the original mailbox and all eight digits for verified email. The six-digit TOTP commands serve legacy callers.

### Assertion-only clients

The shared `IIdentityChallengeClient<string, EmailChallengeResponse, VerifiedEmailCredential>`
and `IIdentityAssertionClient<PasswordIdentityCredential>` expose credential-specific
operations separately from `IdentityService` token exchange. The standard
`AddIdentity` registration supplies the typed clients. A server-side adapter that
selects the registered application per operation may instead construct
`VerifiedEmailChallengeClient` or `PasswordIdentityAssertionClient` with a
credential-safe `HttpClient` and an immutable
`IdentityAssertionOptions(app, identityOrigin, "/auth")`. It need not invent
access-token or resource-token endpoints. Resolve the origin from trusted
registration, with no redirect, credential logging or unsafe POST retry.

### Future app-scoped wire migration

The [held typed wire preparation](../docs/rfc8693-exchange.md#held-app-scoped-typed-wire-preparation)
records the owner-approved #45 wire shape and invented structural fixtures.
Framework #65 published the additive immutable request and response contracts
in the signed 5.0.188 release. The current registered legacy clients above
remain unchanged. An internal, **unregistered** `AppLoginClient` now composes
the existing selected app/origin and credential-safe client/deadline policy
with the shared wire encoder and bounded structural outcomes. It refuses
explicit alternate Host or credential headers, contradictory response metadata
and unconfirmed transport results. Its tests use strict invented non-forwarding
response handlers only. Delivery acceptance
and an additional-method prompt are not sign-in; a 200 candidate never
exposes an assertion value or establishes a session. No actual new client
registration, route, provider request or credential verification is enabled.
Adopt only with the owning server, qualified assertion boundary and coordinated
consumers after their exact release and acceptance gates.

### Shared authenticated Platform API transport

The named Platform API HttpClient uses the standard resilience pipeline but
disables automatic retries for unsafe HTTP methods (POST, PATCH, PUT, DELETE
and CONNECT). An unconfirmed response to a mutation is not a permission to
repeat it; the application must reconcile the result using its own durable
identity or verified readback before explicitly retrying. This policy also
applies to unsafe-method reads and nominally idempotent writes: a consumer
which needs an explicit replay policy must own and verify its operation
semantics, rather than enabling generic automatic retries.

Safe-method retries, ordinary timeouts and circuit breaking retain the
standard bounded resilience behavior. Identity credential transports,
authentication headers and per-container option registration are unchanged.

### 3. Integration with Other Niobium Packages
Niobium.Channel.Identity is designed to work seamlessly with:
- `Niobium.Channel.Identity.Blazor` for Blazor UI integration
- `Niobium.Channel.Profile` for user profile management
- All other Niobium.* packages

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
