# Niobium.Platform.Functions

Niobium.Platform.Functions provides foundational infrastructure, utilities, and extension points for building scalable, maintainable .NET business function apps. It includes abstractions and helpers for dependency injection, configuration, caching, error handling, analytics, and HTTP operations, making it easier for consumer projects to integrate with modern cloud and serverless platforms.

## What is this project about?
- Extends the host builder for registration and the Functions worker builder for middleware installation.
- Provides abstractions for caching, configuration, and error retrieval.
- Includes helpers for HTTP request/response handling, analytics (App Insights), and validation.
- Used as a core dependency by Niobium.* and consumer projects (e.g., Niobium.Invoicing.*) to standardize platform integration and reduce boilerplate.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET function app project:

```
dotnet add package Niobium.Platform.Functions
```

### 2. Register Platform Services
In your application's startup or DI configuration, use the provided extension methods:

```csharp
using Microsoft.Azure.Functions.Worker.Builder;
using Niobium.Platform.Functions;

var builder = FunctionsApplication.CreateBuilder(args);

// Register platform services
builder.AddPlatform();
builder.UsePlatform();

var app = builder.Build();
// ...
```

### Shared HTTP repository failure handling

HTTP function invocations use the same [provider-neutral error boundary](../Niobium.Platform/README.md#unhandled-repository-failures-at-the-http-boundary) as ordinary ASP.NET Core hosts through the Functions middleware adaptor. An unhandled typed repository failure produces a fixed, non-cacheable HTTP 503 without internal provider details or a retry instruction. This is not evidence that a write did not commit. The adaptor deliberately does **not** handle non-HTTP trigger exceptions; queue, timer and other worker failures continue to propagate to the worker's configured failure/retry handling. No storage semantic flag, deployment configuration or role grant is changed by this middleware.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
