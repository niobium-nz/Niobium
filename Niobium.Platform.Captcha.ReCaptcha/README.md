# Niobium.Platform.Captcha.ReCaptcha

Niobium.Platform.Captcha.ReCaptcha provides Google reCAPTCHA v3/v2 integration and risk assessment for .NET applications using the Niobium.Platform framework. It enables secure, tenant-aware bot protection and visitor risk analysis for APIs and web applications.

## What is this project about?

- Implements the `IVisitorRiskAssessor` interface for Google reCAPTCHA, supporting token validation and risk scoring.
- Provides a DI module for easy registration and configuration in .NET and Azure Functions projects.
- Supports hostname-based secret lookup and a permissive pre-production assessor.
- Enables secure, extensible bot protection and risk assessment for consumer projects.

## Getting Started

### 1. Install the NuGet Package

```sh
dotnet add package Niobium.Platform.Captcha.ReCaptcha
```

### 2. Configure the host

```csharp
using Niobium.Platform.Captcha.ReCaptcha;

builder.AddCaptcha();
```

Bind `CaptchaOptions.Secrets` through private configuration. The Google assessor looks up the uppercase hostname, then its underscore form and matching suffixes. Verify the expected hostname and effective mapping for each site. The service collection overload accepts a configuration delegate. Populate the existing `Secrets` dictionary there.

### 3. Assess a visitor

```csharp
// Inject IVisitorRiskAssessor as riskAssessor.
bool accepted = await riskAssessor.AssessAsync(token, hostname: trustedHostname,
    clientIP: verifiedAddress, cancellationToken: cancellationToken);
```

The default failure path can throw. The host overload selects a permissive assessor in pre-production and `IsDisabled` can select it explicitly. Verify the environment and resolved implementation. A risk assessment cannot establish user identity or tenant ownership.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
