# Niobium.Channel.Profile

Channel Profile calls the configured Profile authority using the authenticated client’s Identity token. Register Channel Identity and choose the correct application and subject before reading a profile.

## Getting started

```sh
dotnet add package Niobium.Channel.Profile
```

```csharp
Niobium.Channel.Profile.DependencyModule.AddProfile(builder.Services,
    options => options.ProfileServiceHost = profileOrigin);
```

Inject `IProfileService<T>` for ordinary reads and merges. For registration checks, use `IAuthoritativeProfileService<T>` and supply the browser request-option and streaming setters documented in [Profile authority](https://github.com/niobium-nz/Niobium/blob/main/docs/profile-and-role-provisioning.md). Treat unavailable or ambiguous responses as unresolved.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
