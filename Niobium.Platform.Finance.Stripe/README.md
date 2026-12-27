# Niobium.Platform.Finance.Stripe

Niobium.Platform.Finance.Stripe provides seamless integration with the Stripe payment gateway for .NET applications using the Niobium.Platform.Finance framework. It implements payment processing, refunds, setup intents, and webhook handling, enabling secure and extensible Stripe-based payment flows.

## What is this project about?

- Implements the `IPaymentProcessor` interface for Stripe, supporting charge, refund, authorize, validate, and complete operations.
- Maps supported operations to Stripe payment intents, setup intents and refunds through an internal adapter.
- Handles Stripe webhook events (charge, refund, setup intent) and maps them to Niobium.Finance domain events.
- Supplies DI modules for easy registration and configuration in .NET and Azure Functions projects.
- Supports localization and custom error mapping for Stripe-specific payment errors.

## Getting Started

### 1. Install the NuGet Package

```sh
dotnet add package Niobium.Platform.Finance.Stripe
```

### 2. Register the Stripe processor

```csharp
using Niobium.Platform.Finance.Stripe;

builder.AddFinance();
```

The host overload binds `PaymentServiceOptions`. Provide the `Secrets` and `Hashes` dictionaries keyed by tenant through trusted private configuration. The adapter also accepts an uppercase tenant key with hyphens replaced by underscores. The Stripe registration installs the base Finance services and a card processor. Use the base `UsePlatformPayment()` extension separately for request and webhook middleware.

### 3. Call the public service

Inject `IPaymentService`. Supply the authorized `Tenant` and `Target` on `ChargeRequest`, and select `PaymentChannels.Cards`. Check the account data required by each operation. Processor and integration classes are internal. Verify callback authority, tenant matching and duplicate handling. Reconcile uncertain outcomes before submitting another operation.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
