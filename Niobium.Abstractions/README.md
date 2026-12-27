# Niobium.Abstractions

Niobium.Abstractions provides the foundational interfaces, base types, and contracts for the Niobium framework. It enables modular, testable, and extensible business application development by defining the core abstractions used throughout the Niobium ecosystem.

## What is this project about?
- Defines essential interfaces (e.g., `IRepository<T>`, `IUserInput`, `IDomainEvent`) and base types for domain-driven design, error handling, and extensibility.
- Supplies common contracts to framework adapters and consumer projects.
- Ensures a consistent contract for business entities, events, and error payloads.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:

```
dotnet add package Niobium.Abstractions
```

### 2. Use the Abstractions in Your Code
Implement the interfaces and use the base types in your domain and infrastructure code:

```csharp
using Niobium;

public class Invoice
{
    [EntityKey(EntityKeyKind.PartitionKey)]
    public string Tenant { get; set; } = string.Empty;

    [EntityKey(EntityKeyKind.RowKey)]
    public string ID { get; set; } = string.Empty;
}

public class MyInput : IUserInput
{
    public void Sanitize() { /* ... */ }
}
```

### 3. Integrate with Other Niobium Packages
Use business names for keys and keep storage encoding in the model. Put transitions in `GenericDomain<T>` and use `IRepository<T>` for persistence. See [model contracts](https://github.com/niobium-nz/Niobium/blob/main/docs/model-contracts.md).

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
