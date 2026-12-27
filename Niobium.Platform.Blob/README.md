# Niobium.Platform.Blob

Niobium.Platform.Blob provides abstractions, entitlement descriptors, and DI modules for secure, role-based, and personalized access to Azure Blob Storage in .NET applications. It enables fine-grained access control, signature issuance, and resource management for cloud file storage.

## What is this project about?
- Implements DI modules for registering blob storage controls and entitlement management.
- Provides role-based and personalized entitlement descriptors for secure access.
- Supplies helpers for signature issuance and resource control.
- Used by consumer projects to standardize and secure Azure Blob Storage integration.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:

```
dotnet add package Niobium.Platform.Blob
```

### 2. Register file access

```csharp
using Niobium.Platform.Blob;

builder.Services.AddFile(options =>
    options.FullyQualifiedDomainName = "example.blob.core.windows.net");
```

The server uses its own identity for ordinary operations. Bind `StorageBlobOptions` from trusted configuration if the server also needs a key for issuing SAS credentials.

### 3. Review delegated access

`AddBlobResourceTokenSupport` registers a control and issuer alongside Identity. Configure the host and its identity middleware, then review `GrantBlobEntitlementTo` or `GrantBlobPersonalizedEntitlementTo`. Check the resolved account because descriptor registration also reads conventional configuration. The standard SAS covers a container. A prefix within that container cannot isolate tenants. See [grant scope](https://github.com/niobium-nz/Niobium/blob/main/docs/resource-access.md).

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
