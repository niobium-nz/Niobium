# Niobium.Identity

Niobium.Identity provides core abstractions, helpers, and types for authentication, authorization, and identity management in the Niobium ecosystem. It defines contracts for login flows, authentication results, and identity utilities for business applications.

## What is this project about?
- Defines types for login results, authentication results, and identity helpers.
- Supplies enums and contracts for authentication kinds and flows.
- Used as a foundational dependency by Niobium.Channel.Identity and other Niobium.* packages for secure authentication and identity management.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:

```
dotnet add package Niobium.Identity
```

### 2. Use the Types and Helpers in Your Code
Use the provided types and helpers for authentication and identity management:

```csharp
using Niobium.Identity;

var identity = IdentityHelper.BuildIdentity(appGuid, "user@example.com");
var isValid = IdentityHelper.TryParseAppAndUserName(identity, out var app, out var username);
```

This helper formats an identity string. It performs no authentication. Use `TokenExchangeProtocol` for the shared application exchange and the Channel typed challenge client for standalone Identity verified email. The six-digit TOTP helper belongs to the legacy protocol.

### Held additive app-scoped request contracts

`AppLoginEntry` and `AppLoginRequest` are the held immutable source contracts
for the owning service's future typed login migration. Their factories validate
structure only and never authenticate or select an app, policy, or user.
`AppLoginRequest.TryParse` builds the same immutable structure from an already
parsed, caller-bounded JSON element and returns no candidate for malformed
or unsupported input. The caller owns body limits, authority and effects. Use the
canonical channel encoder; never log the inputs. Existing scalar `IAuthenticator`
and other published client contracts remain unchanged. See the
[coordinated migration and acceptance limits](../docs/rfc8693-exchange.md#held-app-scoped-typed-wire-preparation).
This is not a published package or activated service path.

### 3. Integrate with Other Niobium Packages
Niobium.Identity is automatically referenced by Niobium.Channel.Identity and other Niobium.* packages. Just add the relevant Niobium.* packages to your project and use the shared contracts and helpers.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
