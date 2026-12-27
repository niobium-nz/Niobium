# Niobium.Platform.Profile

Niobium.Platform.Profile provides user profile management infrastructure and DI modules for .NET applications. It enables seamless integration of user profile data, preferences, and extensibility points, supporting both platform and business-specific profile scenarios.

## What is this project about?
- Implements platform-level profile services and dependency modules.
- Provides abstractions for profile retrieval, update, and extension.
- Used by Niobium.* and consumer projects to standardize user profile management and integration.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:

```
dotnet add package Niobium.Platform.Profile
```

### 2. Choose the authentication mode

```csharp
using Niobium.Platform.Profile;

builder.AddProfile(useServicePrincipalAuthentication: true);
```

The host binds `ProfileOptions`. Configure `ProfileServiceHost` and `ProfileAppID` for workload calls. For client-token authentication call `builder.AddProfile(useServicePrincipalAuthentication: false)` explicitly to distinguish this adapter from the base registration. Choose the mode before the first registration.

### 3. Use the typed service

Inject `IProfileService<T>` for `RetrieveAsync(tenant, user)` and `MergeAsync(tenant, user, profile)`. For authoritative reads and conditional first creation, inject `IAuthoritativeProfileService<T>`. The model must implement `IProfile`. See [Profile authority](https://github.com/niobium-nz/Niobium/blob/main/docs/profile-and-role-provisioning.md).

## Workload identity

Service-principal Profile authentication is scoped to the configured container's
immutable service host, resource and credential instance. Azure's credential
owns token caching; no process-static token or lock is shared among authorities.
Set `ProfileOptions.WorkloadIdentityClientId` explicitly when the host uses a
specific workload identity. An explicit client ID selects that identity for both
managed and federated workload authentication and excludes unrelated environment,
developer and interactive credential fallbacks. Otherwise the existing
DefaultAzureCredential selection applies. Rebuild the service container for authority changes. A
consumer may inject the shared `IAuthoritativeProfileService<T>` for fresh reads
and conditional first creation; no separate HTTP stack or raw credential is
needed. Existing ordinary profile operations retain their legacy behavior.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
