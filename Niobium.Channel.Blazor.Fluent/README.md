# Niobium.Channel.Blazor.Fluent

Niobium.Channel.Blazor.Fluent is a Blazor WebAssembly UI framework for rapid, professional, and consistent business application development, built on top of the Niobium framework. It provides reusable, extensible, and mobile-first UI components using Microsoft Fluent UI for Blazor, enabling fast implementation of CRUD, forms, and data-driven experiences.

## What is this project about?
- Provides advanced, property-driven UI components for Blazor (e.g., `StackEditView`, `CardDisplayView`).
- Ensures a consistent, modern, and mobile-first look and feel for business applications.
- Integrates deeply with Niobium's domain-driven and event-driven architecture.
- Used by consumer projects to quickly build forms, lists, and data entry UIs.

## Getting Started

### 1. Install the NuGet Package
Add the package to your Blazor WebAssembly project.

```sh
dotnet add package Niobium.Channel.Blazor.Fluent
```

### 2. Register the browser and Fluent UI services

```csharp
using Microsoft.FluentUI.AspNetCore.Components;
using Niobium.Channel.Blazor;

builder.Services.AddFluentUIComponents();
builder.Services.AddChannelBlazor();
```

### 3. Supply the component view model

```razor
@using Niobium.Channel.Blazor.Fluent

<StackEditView Data="@myViewModel" />
<CardDisplayView Data="@myListViewModel" />
```

`StackEditView` takes an `IViewModel` and `CardDisplayView` takes an `IListViewModel`. The base component subscribes to refresh requests and unsubscribes on disposal.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
