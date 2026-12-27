# Niobium.Finance

Niobium.Finance provides core abstractions and types for financial transactions, payment processing, and accounting in the Niobium ecosystem. It defines contracts for transaction requests, charge responses, and payment methods for business applications.

## What is this project about?
- Defines types for transaction requests, charge responses, and payment method kinds.
- Supplies the financial contracts used by `Niobium.Platform.Finance`.
- Enables extensible, type-safe financial and payment logic.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:

```
dotnet add package Niobium.Finance
```

### 2. Use the Types in Your Code
Use the provided types for financial operations in your domain and infrastructure code:

```csharp
using Niobium.Finance;

var request = new TransactionRequest
{
    Target = "user-123",
    Delta = 1000,
    Reason = 1,
    Remark = "Initial deposit"
};
```

### 3. Integrate with Other Niobium Packages
Use the existing transaction units and reason values for the application. For a payment, supply the required `ChargeRequest.Tenant` and `Target`. The server configures its processor through `Niobium.Platform.Finance`.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
