# Niobium.Channel.Speech

Channel Speech provides recognition contracts, a conversation model and listening state. The host supplies an `ISpeechRecognizer` implementation.

## Getting started

```sh
dotnet add package Niobium.Channel.Speech
```

```csharp
using Niobium.Channel.Speech;

builder.Services.AddSpeech(configureIdentity);
```

Supply an `Action<Niobium.Channel.Identity.IdentityServiceOptions>` with the registered application's endpoints. For WebAssembly, `AddSpeechBlazor(configureIdentity)` also installs the browser recognizer.

Inject `ISpeechService`. Initialize it, select a language and input source, then call `StartAsync` and `StopAsync`. Check `Current` and `Preview` for conversation state. Keep transcripts private.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
