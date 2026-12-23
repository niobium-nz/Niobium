# RFC 8693 application-token exchange and adoption

[Documentation index](README.md) | [Cross-repository review and completion status](authentication-redesign-review.md)

**Status:** [Framework PR #10](https://github.com/niobium-nz/Niobium/pull/10) shipped the breaking exchange contract in [Platform.Identity 5.0.0](https://www.nuget.org/packages/Niobium.Platform.Identity/5.0.0). The [standalone Identity service contract](https://github.com/niobium-nz/Niobium.Identity/blob/main/docs/authentication/authentication-contract.md) defines the upstream application-bound assertion. The exchange is not an MCP authorization server. The ownership decision below is the migration target; it does not mean Invoicing or the Portal has completed its migration.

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

Invoicing is an existing exception, not a template. Its [local handler](https://github.com/niobium-nz/Niobium.Invoicing/blob/0945e6dde08d4f247a236a0e3bd664c0a6591dcc/src/Niobium.Invoicing.Server/InvoiceAccessTokenMiddleware.cs) repeats the shared entitlement loop. An Invoicing group **is** a registered Identity application: validate the signed application against the selected registration, not an untrusted caller-supplied group. Invoicing's existing domain determines whether its biller is registered. A missing biller and an unavailable registration store have different outcomes; neither means “issue a token with no entitlements.”

[Framework #21](https://github.com/niobium-nz/Niobium/issues/21) tracks differences not solved by descriptors: multiple registered apps on one host, the external resource versus the issued JWT audience, and preserving the existing pre-issuance registration outcome. Prefer configuration and reuse of verified domain facts to another exchange handler. [Invoicing #109](https://github.com/niobium-nz/Niobium.Invoicing/issues/109) also tracks compatibility for its named claims and the signed token marker used to keep ordinary tokens out of MCP. These are migration items, not capabilities already shipped. The [Portal client repair](https://github.com/niobium-nz/Niobium.Invoicing.Portal/issues/1) is independent of the server refactor.

## Configuration

| Owner/options | Meaning |
| --- | --- |
| Platform `IDTokenAudience` | Exact lowercase D-format Identity application GUID used by the strict assertion validator |
| Platform `IDTokenIssuer`, `IDTokenPublicKey` | Trusted Identity assertion issuer and RSA public key |
| Platform `AccessTokenAudience` | Explicit HTTPS service resource; not the old shared generic audience default |
| Platform `AccessTokenIssuer`, `AccessTokenSecret` | Service/environment-specific access-token issuer and symmetric signing material |
| Platform `TokenExchangeClientIds` | Explicit public integration IDs; empty registration denies exchange |
| Channel `App`, `TokenExchangeClientId` | Public exchange registration; the client ID defaults to the application GUID |
| Channel `AccessTokenHost`, `AccessTokenEndpoint`, `AccessTokenAudience` | Token endpoint and exact target service resource |
| Channel browser hook / Blazor registration | Per-request browser redirect behavior; required on the browser exchange path |

Actual issuer/resource/client values and keys are operator configuration. Do not copy example identifiers into production or put private signing material in browser settings. Current option validation is not a complete startup validator for every approved target requirement; verify effective settings and fail closed.

A public client ID identifies a registration; it does not authenticate a confidential integration. The generic endpoint rejects supplied confidential-client credentials, actor-token exchange and the `audience` parameter. It rejects any `scope` parameter rather than pretending generic roles are OAuth scopes. Its allowlist has one service-wide assertion audience and resource, not a per-client multi-resource registry.

`ParseIdentityAssertionAsync` requires the configured Identity issuer, RSA-SHA256 signature, expiry/validity bounds, one exact integration audience, one nonempty user GUID and one matching application claim. Its clock skew is one minute. Assertions remain reusable within their accepted lifetime for the existing client refresh flow; no one-time assertion or new `jti` contract is claimed. OAuth authorization codes require a separate atomic one-time store.

## Host and client migration

Functions consumers must expose a POST route matching the configured endpoint and fail closed when middleware does not handle it. Their old GET-only binding and empty success fallback are not repaired by installing a package. A service that combines authorization-code and exchange grants needs an intentional grant dispatcher, not generic middleware that rejects the other grant or all scopes.

Channel's exchange method no longer reads a token from the `Authorization` response header. Its Identity authentication method and resource-token method remain separate protocols. Update server and client packages together; the owner-approved breaking cutover does not require two permanent dialects.

The native client registration disables redirects through the shared client policy, which takes precedence over host-wide redirect defaults. The standard retry policy disables retries for unsafe methods. Blazor sets the browser fetch redirect option to `error`. Configure an equivalent transport when constructing `IdentityService` directly. In a multi-user server UI, keep saved tokens in the individual login transaction.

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
