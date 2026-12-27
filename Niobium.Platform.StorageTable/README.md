# Niobium.Platform.StorageTable

Niobium.Platform.StorageTable provides abstractions, dependency injection modules, and helpers for integrating Azure Table Storage (and compatible storage) into .NET applications. It enables secure, role-based, and personalized access to storage tables, supporting entitlement management, SAS token issuance, and repository patterns.

## What is this project about?
- Implements DI modules for registering Azure Table Storage repositories and controls.
- Provides entitlement descriptors for role-based and personalized access to storage tables.
- Supplies helpers for SAS token issuance and resource control.
- Used by Niobium.* and consumer projects to standardize, secure, and extend Azure Table Storage integration.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:

```
dotnet add package Niobium.Platform.StorageTable
```

### 2. Register Table access

```csharp
using Niobium.Platform.StorageTable;

builder.Services.AddDatabase(options =>
    options.FullyQualifiedDomainName = "example.table.core.windows.net");
```

This registers `IRepository<T>` and `IQueryableRepository<T>`. Use `RetrieveAsync(partition, row)` for a single item or `QueryAsync(partition, firstRow, lastRow, limit)` for a bounded range of trusted keys. The configured server identity needs data-plane rights.

### 3. Review delegated access

The host overload `builder.AddDatabaseResourceTokenSupport()` binds Identity settings and registers Table grant support. Configure the signing account key privately under `StorageTableOptions` and install Identity middleware. Check the exact descriptor and scope. The personalized descriptor uses a user prefix and the default control does not restrict rows. See [resource controls and configuration](https://github.com/niobium-nz/Niobium/blob/main/docs/resource-access.md).

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
