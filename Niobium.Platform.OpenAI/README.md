# Niobium.Platform.OpenAI

Niobium.Platform.OpenAI provides abstractions, dependency injection modules, and helpers for integrating OpenAI-powered language models (such as GPT) into .NET applications. It enables secure, configurable, and extensible access to OpenAI APIs for tasks like conversation analysis, summarization, and more.

## What is this project about?
- Exposes `IOpenAIService.AnalyzeSOAPAsync` for conversation analysis.
- Provides DI modules for registering OpenAI services and configuration.
- Supports system prompts, conversation analysis, and result formatting.
- Used by consumer projects to easily add AI-powered features.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:

```
dotnet add package Niobium.Platform.OpenAI
```

### 2. Configure the host

```csharp
using Niobium.Platform.OpenAI;

builder.AddOpenAI();
```

Bind `OpenAIServiceOptions` from trusted configuration. Set `Endpoint`, private `Secret` and `SystemPrompts` keyed by integer analysis kind. The client attaches the secret to the configured endpoint. Review the destination, sensitive inputs, logging and HTTP retry policy.

### 3. Analyze a conversation

```csharp
// Inject IOpenAIService as service.
var result = await service.AnalyzeSOAPAsync(id, kind, conversation,
    outputLanguage, cancellationToken);
```

Check the returned result before use. Define supported prompt keys and response validation in the consuming application.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
