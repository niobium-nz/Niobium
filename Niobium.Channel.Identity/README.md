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

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddIdentity(options =>
{
    options.App = "YourAppName";
    // Configure additional options as needed
});
```

### 3. Use Authentication Services in Your Application
Inject and use the provided services in your application:

```csharp
@inject IAuthenticator Authenticator
```

- `IAuthenticator` provides methods for login, logout, and authentication state.
- Use login commands (e.g., `TOTPLoginCommand`) for advanced scenarios.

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

### 4. Integration with Other Niobium Packages
Niobium.Channel.Identity is designed to work seamlessly with:
- `Niobium.Channel.Identity.Blazor` for Blazor UI integration
- `Niobium.Channel.Profile` for user profile management
- All other Niobium.* packages

## Contributing

Contributions are welcome! To contribute:
1. Fork the repository
2. Create a feature branch
3. Make your changes with clear commit messages
4. Submit a pull request

Please ensure your code follows the existing style and includes appropriate tests and documentation.

## License

This project is licensed under the MIT License. See the [LICENSE](LICENSE) file for details.
