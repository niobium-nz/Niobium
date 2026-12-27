# Niobium.Channel.Speech.Blazor

This package connects the Channel speech recognition service to the browser through JavaScript interop.

## Getting started

```sh
dotnet add package Niobium.Channel.Speech.Blazor
```

```csharp
using Niobium.Channel.Speech.Blazor;

builder.Services.AddSpeechBlazor(configureIdentity);
```

Supply the Channel Identity options delegate as `configureIdentity`. Omitting it registers only the browser recognizer, so the application must already have registered `ISpeechService`.

```razor
@using Niobium.Channel.Speech.Blazor
<SpeechComponent />
```

The component initializes the speech service and loads the browser speech SDK. Review the host's script and microphone policies. Inject `ISpeechService` for listening controls and recognized conversation state.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
