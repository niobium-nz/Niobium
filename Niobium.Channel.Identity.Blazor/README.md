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

By default, `<EmailLogin />` keeps the existing six-digit scalar login. For standalone Identity verified email, implement a service-owned page using `IIdentityChallengeClient<string, EmailChallengeResponse, VerifiedEmailCredential>`. Preserve the mailbox, challenge ID and eight digits. Pass the resulting assertion to `IVerifiedIdentityAuthenticator.CompleteLoginAsync`. See the [exchange and client guide](https://github.com/niobium-nz/Niobium/blob/main/docs/rfc8693-exchange.md). Route visibility does not establish backend authorization.

For the coordinated app login migration, set the existing `IDTokenIssuer` and
`IDTokenAudience` (the registered app GUID in D format) and opt in through
[`AddAppLoginClient` and `CreateWithBearerValidation`](../docs/rfc8693-exchange.md#opt-in-app-login-and-assertion-verification).

Once the server and the app are ready, select the protocol on the component.

```razor
@using Niobium.Channel.Identity.Blazor

<EmailLogin UseAppLogin="true" />
```

Registration alone leaves the default unchanged. The component requests
delivery, submits the mailbox and six-digit string to the same app route,
and exchanges only a verified assertion. Remember me starts unchecked.
The component never retries a failed request as a legacy login. Keep
service-specific registration and approval steps in the owning service.
Test CORS, account changes, cancellation and logout before switching callers.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
