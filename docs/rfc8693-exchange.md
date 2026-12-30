# RFC 8693 application-token exchange and adoption

[Documentation index](README.md) | [Historical cross-repository review](authentication-redesign-review.md)

**Status:** [Framework PR #10](https://github.com/niobium-nz/Niobium/pull/10) shipped the breaking exchange contract in [Platform.Identity 5.0.0](https://www.nuget.org/packages/Niobium.Platform.Identity/5.0.0). The [standalone Identity service contract](https://github.com/niobium-nz/Niobium.Identity/blob/main/docs/authentication/authentication-contract.md) defines the upstream application-bound assertion. The exchange is not an MCP authorization server. The original 5.0.0 release is historical. [Framework #21](https://github.com/niobium-nz/Niobium/issues/21) completed the later shared single-handler migration support in signed packages 5.0.120. [Identity's coordinated rollout ledger](https://github.com/niobium-nz/Niobium.Identity/blob/main/docs/authentication/rollout-and-acceptance.md#shared-exchange-repair-24-december-2026) records actual Invoicing adoption, matching local Release Portal browser verification, and ordinary read-only production deployment evidence. This does not qualify every current consumer, a hosted Portal or real elapsed browser expiry; verify the exact versions and remaining gates.

This guide describes framework APIs, limitations and consumer migration. It does not redefine the central Identity service contract or Invoicing business policy.

## Package responsibilities

```mermaid
flowchart LR
    Contract["Niobium.Identity - exchange wire contract"]
    Platform["Niobium.Platform.Identity - parser and generic exchange"]
    Channel["Niobium.Channel.Identity - authentication and exchange client"]
    Blazor["Niobium.Channel.Identity.Blazor - UI integration"]
    ID["Identity service - authentication and Profile trust"]
    INV["Invoicing - OAuth server and business policy"]
    Contract --> Platform
    Contract --> Channel
    Channel --> Blazor
    Platform --> INV
    Blazor -->|"Used by service-owned UI"| INV
    ID -->|"Integration-bound assertion"| Platform
```

Arrows show responsibilities and reuse, not a complete ProjectReference graph. Browser/server library presence does not deploy a UI or authentication service. Profile adapters retain their distinct workload/client-token modes; the Invoicing server must preserve workload mode. Use the canonical Identity guide for those trust boundaries.

## Released framework APIs and behavior

<a id="rule-exchange"></a>

<!-- rule:exchange -->
Use the shared POST form and no-store OAuth JSON response. Bind the public client, exact resource, registered application and signed assertion before eligibility or grants. Reject application tokens at scoped endpoints. Upgrade clients before enabling RFC subject-error migration.
<!-- /rule -->

| Component | Responsibility | Important limit |
| --- | --- | --- |
| [TokenExchangeProtocol](../Niobium.Identity/TokenExchangeProtocol.cs) | RFC 8693 wire values, form construction and JSON response/error types | Subject token is a proprietary JWT, not an OIDC ID token |
| [TokenExchangeRequest](../Niobium.Platform.Identity/TokenExchangeRequest.cs) | Parses the supported single-resource public-client subset | Parsing is not assertion validation, client authentication or authorization |
| [PrincipalParser](../Niobium.Platform.Identity/PrincipalParser.cs) | New strict `ParseIdentityAssertionAsync` path | Existing callers of the legacy parser are not all migrated |
| [AccessTokenMiddleware](../Niobium.Platform.Identity/AccessTokenMiddleware.cs) | POST/form exchange and OAuth JSON response replacing legacy GET/header output | Generic role/entitlement issuance; not Invoicing's scope-aware authorization server |
| [Channel IdentityService](../Niobium.Channel.Identity/IdentityService.cs) | Form POST and JSON access-token parsing | Identity authentication still uses its existing separate header/challenge contract |
| [Channel DI](../Niobium.Channel.Identity/DependencyModule.cs) and [Blazor DI](../Niobium.Channel.Identity.Blazor/DependencyModule.cs) | Shared client-specific redirect policy, unsafe-method retry control and browser hook | Directly constructed clients need equivalent transport settings |

The middleware recognizes the configured access-token route, default `/token`. It requires POST and form content, rejects query parameters and ambiguous/unsupported forms, validates a registered public client and the exact HTTPS resource, then validates the assertion. It returns `access_token`, `issued_token_type`, `token_type` and `expires_in` as JSON. The former `Authorization` response header is not an exchange success contract. Responses carry `Cache-Control: no-store` and `Pragma: no-cache`.

## Generic exchange sequence

```mermaid
sequenceDiagram
    participant Client as Channel Identity client
    participant Middleware as AccessTokenMiddleware
    participant Parser as Strict assertion parser
    participant Policy as Generic role and entitlement providers
    participant Builder as Service token builder
    Client->>Middleware: Form POST with client_id, JWT assertion and resource
    Middleware->>Middleware: Validate method, form, client and target
    Middleware->>Parser: Validate exact Identity issuer and application audience
    Parser-->>Middleware: Validated Identity subject and application
    Middleware->>Policy: Resolve existing generic roles and entitlements
    Policy-->>Middleware: Generic application grants
    Middleware->>Builder: Build access token for requested resource
    Builder-->>Middleware: Signed service token
    Middleware-->>Client: No-store OAuth JSON response
```

The shared middleware takes the verified subject and registered application, reads the default and assigned roles, and evaluates the host's [`IEntitlementDescriptor`](../Niobium.Identity/IEntitlementDescriptor.cs) registrations. Each descriptor receives the tenant, user and role and returns [resource type, resource and permission](../Niobium.Identity/EntitlementDescription.cs). The middleware groups these into resource claims. Zero grants is a valid result: it does **not** veto issuance, remove the default role or signal a registration error.

### One service endpoint, one shared exchange implementation

A service hosts `/token`; the **shared package** should implement its HTTP protocol, assertion validation, role lookup, entitlement assembly and token construction. Register service-specific resource grants through the existing descriptors. Do not copy the middleware/role reader or add another arbitrary-claims policy. The standalone Identity service authenticates users and issues assertions; it does not know which users are registered billers.

Invoicing's historical duplicate path was an exception, not a template. Its [former local handler](https://github.com/niobium-nz/Niobium.Invoicing/blob/0945e6dde08d4f247a236a0e3bd664c0a6591dcc/src/Niobium.Invoicing.Server/InvoiceAccessTokenMiddleware.cs) repeated the shared entitlement loop. An Invoicing group **is** a registered Identity application: validate the signed application against the selected registration, not an untrusted caller-supplied group. Invoicing's existing domain determines whether its biller is registered. A missing biller and an unavailable registration store have different outcomes; neither means “issue a token with no entitlements.”

[Framework #21](https://github.com/niobium-nz/Niobium/issues/21) shipped the narrow shared support described below in 5.0.120; the original 5.0.0 release does not contain it. [Invoicing #109](https://github.com/niobium-nz/Niobium.Invoicing/issues/109) and [PR #119](https://github.com/niobium-nz/Niobium.Invoicing/pull/119) record adoption and removal of duplicate transport and role evaluation. [Portal client repair](https://github.com/niobium-nz/Niobium.Invoicing.Portal/issues/1) was verified using the real locally served Release browser against matching TEST. Consult the owning rollout evidence for exact limitations.

### Configured application selection, eligibility and token purpose

The middleware selects a registered logical application before validating the signed assertion. With `TokenExchangeApplicationIds = null`, the existing single strict `IDTokenAudience` configuration is used; a supplied registry (including an empty array) is authoritative and does **not** fall back. With more than one configured app, a selector is required. `TokenExchangeApplicationHeader` identifies the header (e.g. Invoicing's existing `X-Invoicing-Application`); duplicates, unknown apps, missing selection for multiple apps, invalid/empty GUIDs and malformed registries fail. The selector conveys no authority: `PrincipalParser.ParseIdentityAssertionAsync` verifies its exact audience and signed GroupSid.

Set `TokenExchangeResource` to the public HTTPS exchange resource when it differs from the internal `AccessTokenAudience`. The form's resource must exactly match the configured public value; the JWT audience remains the configured internal audience. A null resource preserves old same-resource behavior; an explicit blank resource refuses exchange. The parser refuses ownership fields, non-UTF-8 declared charset, duplicate/ambiguous parameters, and bodies exceeding 64 KiB even without Content-Length. A service can configure its existing lower assertion length cap.

Hosts with an existing registration requirement may register one `ITokenExchangeEligibility` adapter to that domain read/check. This interface receives only verified tenant/user GUIDs and cancellation; it returns `Eligible`, `RegistrationRequired`, `Denied` or `Unavailable`. The shared middleware owns the corresponding success path or errors (`registration_required`, `invalid_grant`, `temporarily_unavailable` / 503). It never grants a role or claim on the adapter's behalf. Hosts without registration business rules need no adapter; multiple adapters are a configuration error, not alternative issuance paths. Keep existing `IEntitlementDescriptor` and Role storage unchanged. Empty grants alone do not reject a valid registered principal.

All shared application exchanges add the signed `Niobium.Identity.Constants.ApplicationExchangeResourceClaim` (`NB-ApplicationExchangeResource`). It identifies the verified external resource; it is not an OAuth scope or a resource permission. A host with a separate delegated token protocol must reject this marker at scoped endpoints (retain recognition of its previously issued legacy marker until those tokens expire). Use standard signed Sid and GroupSid, not duplicate local aliases unless a separately verified client migration requires them.

The existing [middleware contract tests](../tests/Niobium.Platform.Tests/ApplicationExchangeMiddlewareTests.cs) execute the actual shared parser, token builder, default/assigned role read and descriptor evaluation; invalid requests never fall through or evaluate grants. They include the legacy single-app case, two-app binding, empty registry, wrong assertion issuer/group, internal audience, missing/unavailable registration, exact content limits and scope refusal. Consumer deployment acceptance is still distinct.

## Configuration

| Owner/options | Meaning |
| --- | --- |
| Platform `IDTokenAudience` | Exact lowercase D-format Identity application GUID used by the strict assertion validator |
| Platform `IDTokenIssuer`, `IDTokenPublicKey` | Trusted Identity assertion issuer and RSA public key |
| Platform `AccessTokenAudience` | Issued JWT audience; legacy null exchange resource requires this to be explicit HTTPS |
| Platform `AccessTokenIssuer`, `AccessTokenSecret` | Service/environment-specific access-token issuer and symmetric signing material |
| Platform `TokenExchangeClientIds` | Explicit public integration IDs; empty registration denies exchange |
| Platform `TokenExchangeApplicationIds`, `TokenExchangeApplicationHeader` | Optional registered-app registry/selector. Null registry retains strict single `IDTokenAudience`; empty denies all |
| Platform `TokenExchangeResource`, `TokenExchangeSubjectTokenMaximumLength` | Public resource and assertion length; null resource uses `AccessTokenAudience`; explicit blank denies |
| Optional host `ITokenExchangeEligibility` | Existing verified registration fact, not new claims/permission policy |
| Channel `App`, `TokenExchangeClientId` | Public exchange registration; the client ID defaults to the application GUID |
| Channel `AccessTokenHost`, `AccessTokenEndpoint`, `AccessTokenAudience`, `TokenExchangeResource` | Token endpoint, internal audience, and explicit external resource (null resource falls back to audience) |
| Channel `TokenExchangeApplicationHeader` | Optional selector header whose value is the configured App GUID |
| Channel browser hook / Blazor registration | Per-request browser redirect behavior; required on the browser exchange path |

Actual issuer/resource/client values and keys are operator configuration. Do not copy example identifiers into production or put private signing material in browser settings. Current option validation is not a complete startup validator for every approved target requirement; verify effective settings and fail closed.

A public client ID identifies a registration; it does not authenticate a confidential integration. The generic endpoint rejects supplied confidential-client credentials, actor-token exchange and the `audience` parameter. It rejects any `scope` parameter rather than pretending generic roles are OAuth scopes. Its configured applications share one registered public resource and issued audience. It is not a per-client multi-resource registry.

`ParseIdentityAssertionAsync` requires the configured Identity issuer, RSA-SHA256 signature, expiry/validity bounds, one exact integration audience, one nonempty user GUID and one matching application claim. Its clock skew is one minute. Assertions remain reusable within their accepted lifetime for the existing client refresh flow; no one-time assertion or new `jti` contract is claimed. OAuth authorization codes require a separate atomic one-time store.

## Host and client migration

<a id="rule-login"></a>

<!-- rule:login -->
Use the registered challenge or PIN client for current login. Legacy verified email binds the mailbox, challenge ID and eight digits. The opt-in app login accepts six-digit strings and requires a trusted assertion validator. Coordinate server and consumer migration before switching. Keep exchange separate, avoid credential storage, redirects and unsafe retries, and test account switching and logout.
<!-- /rule -->

Functions consumers must expose a POST route matching the configured endpoint and fail closed when middleware does not handle it. Their old GET-only binding and empty success fallback are not repaired by installing a package. A service that combines authorization-code and exchange grants needs an intentional grant dispatcher, not generic middleware that rejects the other grant or all scopes.

Channel's exchange method no longer reads a token from the `Authorization` response header. Its Identity authentication method and resource-token method remain separate protocols. Update server and client packages together; the owner-approved breaking cutover does not require two permanent dialects.

For standalone Identity verified-email login, inject `IIdentityChallengeClient<string, EmailChallengeResponse, VerifiedEmailCredential>`. Call `BeginAsync(email)`, then `RedeemAsync(new(email, challengeId, code))` with the original mailbox, challenge ID and eight ASCII digits including any leading zeroes. Both modes of the [EmailLogin component](../Niobium.Channel.Identity.Blazor/EmailLogin.razor) accept six digits and cannot perform this eight-digit flow. The first sends POST JSON to the configured app's `/applications/{app}/email-challenges`. The second preserves mailbox spelling, leading zeroes and challenge binding, sending POST Basic to the configured `/auth` endpoint. A successful challenge is exact one-field JSON, at most 1 KiB. Redemption accepts only a 200 plus exactly one bearer assertion (at most 8192 characters). This replaces the old six-digit TOTP UI for this Identity service without pretending every legacy login method uses the new flow.

The shared client uses source-generated JSON metadata for challenge, exchange and resource-signature wire contracts, including in trimmed Blazor builds. The host UI keeps the challenge/application/mailbox in its pending transaction and obtains the assertion once. Injectable `IVerifiedIdentityAuthenticator.CompleteLoginAsync(assertion, remember)` exchanges that assertion using the same shared transport and establishes ordinary session state only on success; a returned `LoginResult.Error == "registration_required"` permits the UI to call its own protected registration domain API, then retry the same assertion without spending another email challenge. The pending assertion remains caller-owned in memory, not in browser storage or logs. Backend verification of the assertion and grants remains authoritative. Existing `IAuthenticator` login integrations remain source-compatible. In the Blazor WebAssembly client DI provider, the authentication state provider and update event handler alias the same per-browser instance, so sign-in/logout updates protected views without a forced browser reload. This browser singleton composition is not a multi-user server identity-state design. [Verified client tests](../tests/Niobium.Platform.Tests/VerifiedEmailClientTests.cs) cover exact transport, rejected challenge/redemption, error/retry without duplicate challenge, and the remember choice across automatic renewal, resource-signature caching, reopening, and logout. A session is restored only when a saved Identity assertion exists; stray persisted grants from an older non-remembered session are cleared instead of restoring that session.

The native client registration disables redirects through the shared client policy, which takes precedence over host-wide redirect defaults. The standard retry policy disables retries for unsafe methods. Native credential POSTs request `Cache-Control: no-store`. Blazor sets browser fetch `redirect: error` and `cache: no-store` without adding an application-authored cross-origin header. The standalone issuer's response cache behavior remains an independent issuer contract; do not infer it from the client options. Configure an equivalent transport when constructing `IdentityService` directly. In a multi-user server UI, keep saved tokens in the individual login transaction.

## Original release plan and remaining adoption gates

```mermaid
flowchart TD
    Fix["Resolve candidate review and restore failures"]
    Verify["Current-head framework build and regression tests"]
    Publish["Reviewed breaking release with affected dependents"]
    Identity["Identity adopts actual published packages"]
    Client["Service UI and Channel clients adopt matching packages"]
    Invoice["Invoicing implements OAuth and business authorization"]
    E2E["TEST protocol, Profile and real MCP verification"]
    Fix --> Verify
    Verify --> Publish
    Publish --> Identity
    Publish --> Client
    Identity --> Invoice
    Client --> Invoice
    Invoice --> E2E
```

The first release is [5.0.0](https://www.nuget.org/packages/Niobium.Platform.Identity/5.0.0). The diagram records the rollout sequence, not a statement that every consumer is upgraded. Verify the *actual published versions* and resolved graphs before [consumer upgrades](package-upgrades.md). Coordinated rollout includes a real browser sign-in and renewal against the matching environment; backend health probes cannot verify either.

The initial candidate at `20ce75b5d05b50e8afbd943d2ecbf468eaf0f560` failed package vulnerability auditing in [Publish run 48725472887](https://github.com/niobium-nz/Niobium/actions/runs/48725472887). The updated framework pins patched cryptography and Blazor dependencies and covers repeated validation with the same RSA public key and redirect composition in the platform suite. See the [review ledger](authentication-redesign-review.md) for service work that follows framework publication.


## Client failure contract and server error vocabulary

Use `Error` on the channel's `AccessTokenResponse` and `LoginResult` for a
safe machine-readable failure from any authentication method. Challenge requests
may also return an error; responses with no meaningful error code retain their
status and challenge information. Only a bounded structured JSON error token is
accepted; malformed bodies, duplicated properties, arbitrary free text and
oversized results are status-only. OAuthError is removed from the client models;
update all callers and any local result serialization. The OAuth protocol's JSON
property remains error. LoginResult.StatusCode supplies normalized status for the
known session outcome, so UI logic can distinguish Unauthorized from registration
or transient conditions. It is nullable for flows without a known status.

The channel's `IdentityService` interprets HTTP 400 + `invalid_grant` as
Unauthorized on its returned result (not an HTTP status change). The
authenticator tests that status. Other errors, notably registration required and
temporary failures, retain their original status and existing handling. RFC 6749
section 5.2 defines the normal HTTP 400 wire exchange error.

| Wire code | Origin or meaning |
| --- | --- |
| invalid_request | RFC 6749 section 5.2 / RFC 8693 section 2.2.2: invalid request |
| invalid_client, invalid_scope, unsupported_grant_type | RFC 6749 section 5.2 |
| invalid_target | RFC 8693 section 2.2.2 |
| invalid_grant | RFC 6749 section 5.2; existing Niobium exchange assertion/eligibility rejection convention; separate RFC 8693 alignment migration tracked |
| temporarily_unavailable | RFC 6749 section 4.1.2.1 vocabulary; existing exchange convention with HTTP 503 |
| registration_required | Niobium extension, derived from existing typed application eligibility state |

The shared constants hold recognized *wire strings*, not a closed enum codec.
Retain unrecognized safe codes without interpreting them as known business states.
`TokenExchangeEligibility` remains the typed internal domain/host outcome.
See [RFC 8693 §2.2.2](https://www.rfc-editor.org/rfc/rfc8693#section-2.2.2)
and [RFC 6749 §5.2](https://www.rfc-editor.org/rfc/rfc6749#section-5.2).


### Coordinated RFC 8693 subject-error migration

New channel clients understand both legacy 400/invalid_grant and 400/invalid_request
with the exact non-sensitive `niobium_error_reason: invalid_subject_token`
extension. The latter identifies a rejected assertion, not a request-shape
or application-selection error, so it can map to Unauthorized internally.
Do not map every invalid_request to logout.

After affected clients are upgraded and verified, set
`IdentityServiceOptions.UseRfc8693SubjectTokenErrors` on the exchange host.
False (the default) preserves the current deployment wire contract.
True sends RFC 8693's invalid_request for a refused subject and includes
the extension only when actual assertion/claim validation failed. Invalid
selection or length errors are ordinary invalid_request, with no session
reason. Host eligibility, registration and temporary failures retain their
existing separate behavior. The setting is a compatibility bridge, not a
reason to postpone adopting the RFC profile in new deployments. Verify old/new
client behavior in TEST before changing a deployed host's configuration.

### Authentication method boundary

`IIdentityChallengeClient<TSubject,TChallenge,TCredential>` allows each
challenge method to own its request and response types. The verified-email
adapter owns the existing email challenge path, code validation and Basic
redemption envelope; the method-neutral `IdentityService` owns assertion
exchange and resource authorization, not method-specific credential logic.
The previous email-only convenience methods on IdentityService are removed;
email UI must inject the typed challenge client and pass its assertion
to `IVerifiedIdentityAuthenticator.CompleteLoginAsync`. The common transport
applies credential endpoint, redirect/cache and retry restrictions to both.
No additional method is installed or implied merely by AuthenticationKind.

Standalone Identity POST PIN login uses `IIdentityAssertionClient<PasswordIdentityCredential>`;
it shares secure transport and bounded assertion parsing with verified email. The older GET
RequestIDTokenAsync supports its existing legacy protocol and is not a substitute for PIN POST.


### Held app-scoped typed wire preparation

The owning service's [approved #45 typed request and response contract](https://github.com/niobium-nz/Niobium.Identity/issues/45#issuecomment-8143623386)
defines the future coordinated app-scoped login wire, with lifecycle ownership
in [#47](https://github.com/niobium-nz/Niobium.Identity/issues/47) and
[#48](https://github.com/niobium-nz/Niobium.Identity/issues/48). It is not the
currently released client path above. At framework `37df11aa`, the existing
`IAuthenticator.LoginAsync` and `LoginResult` still expose scalar input and
legacy challenge results. Existing shared channel/UI clients, consumer-owned
Invoicing and Portal transactions and previously deployed fixtures must retain
their current contract until the coherent service and consumer migration is
reviewed and verified. Do not switch these callers on the basis of a held
serializer, structure test, or newly compiled source alone.

The earlier downstream baselines used different versions. Invoicing
[main `d5e3f987`](https://github.com/niobium-nz/Niobium.Invoicing/tree/d5e3f987ef7a0ab2ab1da6bf6ee4d07f79d1c411)
Server declares Channel.Identity 5.0.164 and Platform.Identity 5.0.169,
while Core declares Identity 5.0.178. Portal
[main `a174ad28`](https://github.com/niobium-nz/Niobium.Invoicing.Portal/tree/a174ad289ee95740b5660302c24d0d8ae3579218)
declares Channel.Identity 5.0.174 and Identity 5.0.164 in separate projects.
These are source declarations, not proof of the complete deployed resolved
package graph. Current browser and OAuth transaction checks belong to their
owning consumers and are not replaced by the request array. On those exact
baselines, Invoicing's `InvoiceMcpIdentityLogin`, `InvoiceMcpOAuthBrowser`
and `InvoiceOperationsPage` and its `InvoiceMcpOAuthCompositionTests`,
`OAuthTransactionStorageTests`, `InvoiceOperationsPageTests`,
`InvoiceIdentityExchangeTests` and `BillerRegistrationTests` are retained
consumer acceptance surfaces; Portal retains `Pages/Login.razor` and
`tests/browser/verify_test_portal.py`. Neither consumer has been changed.
Preserve the application-selected, browser transaction and business ownership
boundaries independently of any provider prompt or assertion candidate. The signed additive framework 5.0.188 release is available from
[Framework #65](https://github.com/niobium-nz/Niobium/pull/65). Owning service
compatibility, a qualified concrete assertion boundary, resolved consumer
dependency inspection, coordinated consumer upgrade and actual integration
remain necessary before retiring older readers or routes.

The held additive public CLR contracts are
[`AppLoginEntry`](../Niobium.Identity/AppLoginEntry.cs) and
[`AppLoginRequest`](../Niobium.Identity/AppLoginRequest.cs) in `Niobium.Identity`.
Explicit method factories and a single complete-set validation in `Create`
accept only the four owner-approved interactive request shapes: email delivery
with the credential omitted, email verification with its six-digit string,
username/password, or username/password with one additional authenticator
entry in either order. The request owns a read-only snapshot and derives its
structural shape once; the shape is not caller-supplied or serialized.
The new shared `AppLoginRequest.TryParse(JsonElement, out ...)` accepts a
caller's already parsed and bounded JSON body. It uses the same per-kind
factories and complete-set rule as `Create`, refuses unknown or duplicate
decoded fields, explicit null/blank/numeric values, malformed strings and
unsupported combinations, and returns no candidate on refusal. It retains
no `JsonDocument` reference. The caller owns byte/depth limits, route and mode
admission, and every proof, identity, authority, policy and effect decision.
This consolidates the exact previously delivered, nonregistered owning
Identity structural validator at main `8a298722`; a separate held owning
bridge consumes the typed immutable input before any dependency call rather
than re-reading the parsed body after an await. Its active routes and handlers
remain unchanged. The
internal [app-scoped wire encoder](../Niobium.Channel.Identity/AppLoginWireContract.cs)
consumes that validated request rather than reimplementing set validation. It
emits the canonical case-sensitive field and kind names, preserves exact
nonblank strings and leading-zero ASCII strings, and rejects malformed UTF-16
rather than replacing it. No app, User, policy, public continuation, stored
credential or legacy packed value is inferred. An invalid complete set produces
no wire body. Do not directly serialize or log these CLR inputs.

#### Opt-in app login and assertion verification

[IAppLoginClient](../Niobium.Channel.Identity/IAppLoginClient.cs) takes a
complete interactive request. [AppLoginClient](../Niobium.Channel.Identity/AppLoginClient.cs)
also requires a trusted assertion validator. In a server host with Platform
Identity, select the app and origin from trusted registration. For one
application, given immutable `IdentityAssertionOptions selected`, use the
same [PrincipalParser](../Niobium.Platform.Identity/PrincipalParser.cs)
that verifies assertions during exchange.

```csharp
services.AddAppLoginClient((http, provider) => new AppLoginClient(
    http, selected, provider.GetRequiredService<PrincipalParser>().ParseIdentityAssertionAsync));
```

Use the normal Platform host service defaults, including the service discovery
providers. A bare service collection with Platform HTTP defaults alone lacks
those providers. Keep the selected Identity HTTPS origin fixed through the
entire pipeline. Verify the effective destination in the consuming host.

A browser host without an assertion signing key can delegate verification
to the same trusted Identity app. Set the app, exact audience (the app's
canonical GUID), issuer and HTTPS Identity origin in the existing
`AddIdentityBlazor` registration. Select this verifier explicitly.

```csharp
services.AddAppLoginClient((http, provider) => AppLoginClient.CreateWithBearerValidation(
    http, provider.GetRequiredService<IOptions<IdentityServiceOptions>>().Value));
```

After a valid interactive response, this makes one additional, bodyless
bearer POST to the same app within the original deadline. Identity checks
the signature, issuer, lifetime, audience, subject and active account. The
client requires an empty no-store 204 without a token and checks the original
assertion against its registered issuer, algorithm, app and subject. Reading
the claims alone never establishes trust. Only the original verified assertion
can proceed to the consumer's separate token exchange. On failure, discard
the candidate. Never replay delivery or verification to recover a response.

In a browser, allow the matching origin, JSON content type and Authorization
header on preflight. Expose Authorization on the assertion response. Test both
a failed validation with no exchange and a successful validation followed by
the existing registration and exchange workflow.

For a single-user Blazor WebAssembly app that can proceed directly to
exchange, keep the existing [`AddIdentityBlazor` setup](../Niobium.Channel.Identity.Blazor/README.md#getting-started)
and add the browser registration above. After the server and relying
application support this protocol, select it when creating the component.

```razor
@using Niobium.Channel.Identity.Blazor

<EmailLogin UseAppLogin="true" />
```

`<EmailLogin />` retains the scalar login even with the app client registered.
Opting in requires that client. Recreate the component to change the selection.
The [app command](../Niobium.Channel.Identity.Blazor/AppEmailLoginCommand.cs)
reuses the email and TOTP view models, sends the mailbox for delivery, then
resubmits it with the six ASCII digits, including leading zeroes. No challenge
identifier or pending login is stored. Changing the address clears the code
and the remember choice. Each form tracks its own pending request. A refused
or interrupted operation never selects a legacy route or automatically resends.

Leaving the page cancels pending work. On one `DefaultAuthenticator`
instance, logout or a replacement login supersedes earlier requests.
The authenticator serializes writes to the session store. Network calls
and authentication notifications run outside that lock. Readers cannot
use pending tokens to get claims or start a renewal. Late renewal and
resource replies from an earlier account cannot replace the current grants.
The session version is local to the authenticator. It provides no coordination
between tabs or independent instances.

Cancellation before the authenticator publishes a successful session clears
partial grants. A page closed by the success notification keeps its session.
A client cancellation cannot recall an email or undo an accepted credential.

Only a verified interactive assertion reaches `CompleteLoginAsync`.
Remember me starts unchecked. Selecting it permits the ordinary browser
token storage described above. An accepted return URL must be inside the
current app's base URI. Client navigation preserves an in-memory session.
Keep a service-owned flow if it needs registration, consent or another
operation before exchange. A successful login still needs server-side grants.
[Component tests](../tests/Niobium.Platform.Tests/AppEmailLoginTests.cs)
cover the bound events and HTTP sequence with isolated substitutes for
the remote endpoints and browser storage.

The factory receives the credential-specific client and resolving provider.
Repeated registration keeps the first factory per collection. For per-operation
selection use the public constructor with a credential-safe client and the
applicable trusted registration. Keep scoped dependencies in the resolving
scope. Never derive the origin, app, validator or key from a login entry,
token or prompt. Both methods use only `POST /applications/{app:D}/auth`
on the selected origin. The legacy endpoint setting is ignored.

For a host that chooses a registered app for each operation, apply
`ConfigureAppLoginTransport()` once to the dedicated named or typed client.
For example, an OAuth browser service can keep its own app registry,
timeout and header limits while using the same transport as
`AddAppLoginClient`. A second, general-purpose retry handler could replay
a delivery or spend the same credential twice.

```csharp
services.AddHttpClient("identity-for-registered-apps")
    .ConfigureAppLoginTransport();
```

Configure the primary handler before this call. Keep the registered origin
and validator in trusted host configuration. The extension registers no
app, assertion validator or user session. Test the effective HTTP pipeline
with the host defaults enabled, including a throttled response and an
interrupted POST. Verify one send per call and confirm the actual origin.

The explicit registration reuses the credential transport. It removes factory
loggers and prevents automatic redirects, pooled cookies and POST retries on
native clients. Browser hosts must configure Fetch with redirects blocked,
credentials omitted and caching disabled. Check actual CORS and header
visibility in the browser. Avoid the Platform API client with ambient
credentials. A single deadline includes response reads and assertion
validation. Caller cancellation takes precedence. An unconfirmed transport
or unexpected validator failure produces a sanitized error. Do not repeat
a credential POST automatically.

| Operation and evidence | Result |
| --- | --- |
| Email delivery and exact `202` email prompt | `DeliveryAccepted` confirms acceptance only. Wait for receipt. |
| Username and exact `403` authenticator prompt | `AuthenticatorPrompt` requests a fresh complete pair. A bare or unsupported 403 is a denial. |
| Password, pair or email verification and empty `200` with one signed bearer | `InteractiveAssertionVerified` supplies a fresh `AccessTokenResponse` snapshot after verification. |
| `ValidateBearerAsync(existingAssertion, cancellationToken)` and empty `204` with no assertion | `ExistingBearerValidated` records the service result only. It cannot provide a replacement token. |

A positive response requires `Cache-Control: no-store`. Prompts require the
exact bounded JSON method object (1,024 bytes maximum), one JSON media type,
UTF-8 if specified, no content encoding, consistent lengths and no conflicting
credential headers. A successful assertion or validation response must be
empty after a bounded read. The client checks final header and trailer evidence
before interpreting success. It distinguishes malformed, rejected, denied,
throttled, unavailable and invalid protocol responses. Identity bounds JSON
at 64 KiB. The client limits each bearer to 8,192 characters.

The validator receives the registered app as a canonical GUID audience and
must verify issuer, algorithm, signature, lifetime, exact audience, user and
application. The authenticated identity must carry one nonempty subject and
one matching app. A rejected assertion on a 200 is an invalid protocol response.
Do not log, serialize or persist the bearer. Preserve the caller's separate
transaction, account, authorization, session and exchange checks. The internal
two-argument structural fixture and pure classifier expose candidate outcomes
only. Neither can return a credential.

#### Release and test boundaries

[Invoicing at 6041b35](https://github.com/niobium-nz/Niobium.Invoicing/blob/6041b35a94384bb2188c74906f1fd3b59f67b300/src/Niobium.Invoicing.Server/InvoiceMcpIdentityLogin.cs)
selects a trusted application and origin, then hands an assertion to its
resolver. Its Server declares Channel.Identity 5.0.164 and Platform.Identity
5.0.178. The operations page also depends on a separate exchange. Preserve
both handoffs. [Identity PR #62](https://github.com/niobium-nz/Niobium.Identity/pull/62)
uses Channel.Identity 5.0.190 for its structural TestServer fixture. That
version cannot provide the new verified result.

The [wire](../tests/Niobium.Platform.Tests/AppLoginWireContractTests.cs) and
[structural transport](../tests/Niobium.Platform.Tests/AppLoginTypedClientTests.cs)
fixtures cover complete request validation, both pair orders, canonical
encoding, malformed prompts, cancellation and existing scalar behavior.
[Qualified login](../tests/Niobium.Platform.Tests/QualifiedAppLoginTests.cs)
uses the framework issuer and parser with disposable test keys. It also checks
remote verification, mismatched claims and the absence of automatic retries.
[Transport tests](../tests/Niobium.Platform.Tests/AppLoginTransportTests.cs)
exercise the configured native pipeline, response bounds, final trailers,
cancellation and failure handling without sending a network request.

`AddIdentity`, existing UI and commands, active routes and consumer package
references remain unchanged. Require a published compatible package, resolved
consumer graph, real host and browser checks, transaction and exchange tests
and coordinated migration before switching callers or retiring legacy routes.

### Bounded credential responses

Headers-only credential transport uses a single request-wide deadline started
before sending and carried through response-body parsing. The 30-second cap
matches the standard total resilience budget; an explicitly shorter
HttpClient.Timeout or caller cancellation wins. This also bounds browser and
method-specific assertion/challenge operations even after headers have arrived.
A canceled or stalled body does not become a valid OAuth rejection by inference.

Verified-email challenge receipts remain strictly bounded to 1 KiB and failure
JSON to 4 KiB. A successful token exchange must be JSON at most 256 KiB,
unambiguous for recognized RFC fields and valid for the requested access-token
type. Extra extension fields are ignored within that size bound. Credentials,
assertions and raw provider bodies are not logged or echoed.
