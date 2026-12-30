# Niobium.Channel.Identity.Blazor

Use `AddIdentityBlazor` to connect a Blazor WebAssembly app to the Channel identity client and browser authentication state. The singleton registration assumes a single browser user. Keep multi-user server sessions isolated.

## Getting started

```sh
dotnet add package Niobium.Channel.Identity.Blazor
```

```csharp
using Niobium.Channel.Identity.Blazor;

builder.Services.AddIdentityBlazor(options =>
{
    options.App = registeredApplicationId;
    options.IDTokenHost = identityOrigin;
    options.AccessTokenHost = applicationOrigin;
    options.ResourceTokenHost = applicationOrigin;
    options.TokenExchangeClientId = publicClientId;
    options.TokenExchangeResource = registeredHttpsResource;
    options.AccessTokenAudience = applicationAudience;
});
```

Use a registered application GUID, trusted HTTPS origins and the matching service configuration. The shared Fetch callback blocks redirects, disables caching and omits browser credentials. Remembered tokens are held in JavaScript-accessible storage. Protect the origin and test logout and account switching.

## Choose the login protocol

The legacy `EmailLogin` component implements six-digit TOTP. For standalone Identity verified email, implement a service-owned page using `IIdentityChallengeClient<string, EmailChallengeResponse, VerifiedEmailCredential>`. Preserve the mailbox, challenge ID and eight digits. Pass the resulting assertion to `IVerifiedIdentityAuthenticator.CompleteLoginAsync`. See the [exchange and client guide](https://github.com/niobium-nz/Niobium/blob/main/docs/rfc8693-exchange.md). Route visibility does not establish backend authorization.

For the coordinated app login migration, set the existing `IDTokenIssuer` and
`IDTokenAudience` (the registered app GUID in D format) and opt in through
[`AddAppLoginClient` and `CreateWithBearerValidation`](../docs/rfc8693-exchange.md#opt-in-app-login-and-assertion-verification).
Use separate email delivery and six-digit verification requests on the same
app route. A successful interactive result requires Identity to validate the
original assertion on that route. Exchange only a verified assertion. Test
CORS, account changes, cancellation and logout before switching callers.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
