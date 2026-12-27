# Niobium.Channel

Channel provides view models, commands, loading state, notifications and edit-mode services for client applications. Business domains use the contracts in Niobium.Abstractions.

## Getting started

```sh
dotnet add package Niobium.Channel
```

```csharp
using Niobium.Channel;

builder.Services.AddChannel();
builder.Services.ScanAssemblyForViewModel(typeof(MyViewModel));
```

The scan discovers concrete view models and edit providers in the chosen assembly. After building the host, call `await host.Services.InitializeAsync()` to run the registered bootstrappers.

`AddChannelDomain<TDomain, TEntity>` registers a domain implementing `IDomain<TEntity>` and a load command. Its domain repository is a singleton. Keep client state isolated and enforce permissions on the server.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
