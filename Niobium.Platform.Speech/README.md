# Niobium.Platform.Speech

Niobium.Platform.Speech provides abstractions, dependency injection modules, and helpers for integrating speech-to-text and related speech services into .NET applications. Check caller eligibility before issuing speech credentials.

## What is this project about?
- Implements DI modules for registering speech service controls and entitlement management.
- Registers a role-based transcription descriptor, speech control and signature issuer.
- Supplies helpers for signature issuance and resource control.
- Used by consumer projects to standardize and secure speech service integration.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:

```
dotnet add package Niobium.Platform.Speech
```

### 2. Configure the host

```csharp
using Niobium.Platform.Speech;

builder.AddSpeech();
```

Bind `SpeechServiceOptions.FullyQualifiedDomainName` and `AccessKey` using private host configuration. The service derives its region from the first hostname segment. Verify the destination before use.

### 3. Scope the transcription grant

With Identity configured, `builder.Services.GrantSpeechTranscribeEntitlementTo(role)` describes access for a selected role. `GrantSpeechTranscribeEntitlementToDefaultRole()` applies to the default role. The built-in control matches the speech type and configured resource. It does not check the caller’s role in `GrantAsync`. Enforce eligibility separately before enabling direct client access.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
