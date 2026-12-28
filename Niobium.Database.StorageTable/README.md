# Niobium.Database.StorageTable

Niobium.Database.StorageTable provides a flexible, high-level abstraction for working with Azure Table Storage in .NET and Blazor applications. It enables secure, efficient, and testable access to table storage with support for dependency injection, caching, and advanced configuration.

## What is this project about?
- Implements repository patterns for Azure Table Storage with async CRUD operations.
- Provides dependency injection modules for easy integration in .NET and Blazor projects.
- Supports memory-cached repositories for performance.
- Integrates with Niobium.Identity for secure, token-based access.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET or Blazor project:

```
dotnet add package Niobium.Database.StorageTable
```

### 2. Register Services in Dependency Injection
Add Niobium.Database.StorageTable to your DI container (typically in `Program.cs`):

```csharp
using Niobium.Database.StorageTable;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDatabase(options =>
{
    options.FullyQualifiedDomainName = "youraccount.table.core.windows.net";
    // Server operations use DefaultAzureCredential.
});
```

### 3. Use the Repository in Your Application
For a configured server endpoint, grant the workload the required data-plane rights. A delegated client instead needs an authenticator and an authorized resource grant. Never distribute a signing key to clients.

```csharp
// Inject IRepository<MyEntity> as repository.
var page = await repository.GetAsync(100);
var entity = await repository.RetrieveAsync(tenant, id);
```

- Use `AddMemoryCachedRepository<T>()` only where stale reads and the singleton lifetime are acceptable.
- Supports advanced scenarios with custom options and authentication.

### 4. Integration with Other Niobium Packages
Niobium.Database.StorageTable is designed to work seamlessly with:
- `Niobium.Identity` for authentication and resource tokens
- All other Niobium.* packages

## Provider-neutral failure outcomes (opt-in)
Configure `StorageTableOptions.ReportSemanticFailures = true` only after the
consumer adopts the shared `RepositoryFailureException`. Existing
`IRepository<T>` signatures and default legacy behavior remain unchanged.
The adapter reports a typed failure kind with whole-operation write evidence:
`NotCommitted` only for pre-submission failure or verified rejection of the
first single-attempt write; `PossiblyCommitted` also covers a preceding
successful batch, cancellation/lost response after submission, unknown replay
history and malformed receipts. Read errors have `NotApplicable`; read
cancellation remains cancellation. Mutation cancellation is an outcome exception
with the original cancellation retained internally. Do not infer retry safety
from the kind alone. Reconcile potentially committed work before retry or
release of a durable business fence.

Semantic point retrieval returns null/false only for confirmed entity absence.
A missing table is Unavailable, an unresolved 404 is Unknown and backend
permission failures are AccessDenied; read failures have NotApplicable.
The adapter preserves the same partition-scoped client and selected fields,
using a bounded exact-key query only when the provider returns the ambiguous
common ResourceNotFound response. Legacy nullable-get behavior is unchanged.
See the [method-level repository contract](../docs/domain-data-access.md#storagetable-method-level-behavior)
and verify the exact signed package floor before migrating a consumer.

Opted-in built-in mutation clients disable SDK retries; read clients retain the
configured retry policy. Existing create/replace/version conditions and
partition transaction batches remain; success-if-missing deletion in opted-in
mode uses individual conditional deletes, rather than treating a rejected
multi-row transaction as successful. The overall delete can therefore be
partially committed. A custom factory must not claim single-attempt writes
unless it guarantees the actual mutation request is not retried; otherwise
submitted failure remains uncertain. Native details are restricted diagnostics,
not business decisions or public responses. Test the exact adapter and migrate
each consumer before enabling the option.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
