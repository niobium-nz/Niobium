# Niobium.Platform.Finance

Niobium.Platform.Finance provides a robust, extensible infrastructure for financial operations, payment processing, and accounting in .NET applications. It offers abstractions, middleware, and helpers for integrating payment services, managing account balances, and handling transactions in a secure and auditable way.

## What is this project about?

- Implements the `AccountableDomain<T>` base class for account and transaction management.
- Provides interfaces and implementations for payment services (`IPaymentService`, `IPaymentProcessor`), accounting auditors, and deposit recorders.
- Supplies middleware for payment request and webhook handling in both ASP.NET Core and Azure Functions.
- Enables extensible integration with multiple payment providers (e.g., Stripe, WeChat, Alipay) via the `IPaymentProcessor` interface.
- Used by consumer projects to standardize and accelerate the implementation of financial and payment features.

## Getting Started

### 1. Install the NuGet Package

```sh
dotnet add package Niobium.Platform.Finance
```

### 2. Configure the payment service

```csharp
using Niobium.Platform.Finance;

builder.Services.AddFinance(options =>
{
    options.Secrets = tenantSecrets;
    options.Hashes = tenantHashes;
});
```

Supply the tenant-keyed dictionaries from private configuration. Register an `IPaymentProcessor` for the supported operations. When using Stripe, the Stripe integration's `AddFinance` overload also registers these base services.

### 3. Install the request and webhook middleware

Call `app.UsePlatformPayment()` on an ASP.NET Core application or `middlewareHost.UsePlatformPayment()` through the Functions middleware adapter. Match `PaymentRequestEndpoint` and `PaymentWebHookEndpoint` to deployed routing. Verify authorization and callback authenticity separately.

### 4. Submit a charge

Inject `IPaymentService`. Supply a `ChargeRequest` with the authorized `Tenant` and `Target`, correct amount units, currency, channel and operation-specific fields. Inspect `ChargeAsync` results and reconcile lost responses before retry. A custom `IPaymentProcessor` must implement `ChargeAsync`, `RetrieveChargeAsync` and `ReportAsync`. The latter two require the tenant.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
