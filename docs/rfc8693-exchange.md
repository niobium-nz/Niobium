# RFC 8693 token exchange - framework candidate and adoption

[Documentation index](README.md) | [Cross-repository review and completion status](authentication-redesign-review.md)

**Status:** the source in [PR #10](https://github.com/niobium-nz/Niobium/pull/10) is a breaking-change candidate, not a verified release or a complete MCP authorization server. The shared authentication/assertion/Profile contract is now documented in [Niobium.Identity](https://github.com/niobium-nz/Niobium.Identity/blob/201d1947196d2890d8a852dce75a2fce5d679d7f/docs/authentication/README.md), introduced by [Identity PR #3](https://github.com/niobium-nz/Niobium.Identity/pull/3). Invoicing owns its [service-specific OAuth design](https://github.com/niobium-nz/Niobium.Invoicing/blob/b89a303fe54a59b49189b5ca43982f72e43a542a/docs/authentication-and-mcp-oauth.md). Those documentation links are pinned to candidates so they remain readable before merge.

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

## Candidate APIs and behavior

| Component | Candidate change | Important limit |
| --- | --- | --- |
| [TokenExchangeProtocol](../Niobium.Identity/TokenExchangeProtocol.cs) | RFC 8693 wire values, form construction and JSON response/error types | Subject token is a proprietary JWT, not an OIDC ID token |
| [TokenExchangeRequest](../Niobium.Platform.Identity/TokenExchangeRequest.cs) | Parses the supported single-resource public-client subset | Parsing is not assertion validation, client authentication or authorization |
| [PrincipalParser](../Niobium.Platform.Identity/PrincipalParser.cs) | New strict `ParseIdentityAssertionAsync` path | Existing callers of the legacy parser are not all migrated |
| [AccessTokenMiddleware](../Niobium.Platform.Identity/AccessTokenMiddleware.cs) | POST/form exchange and OAuth JSON response replacing legacy GET/header output | Generic role/entitlement issuance; not Invoicing's scope-aware authorization server |
| [Channel IdentityService](../Niobium.Channel.Identity/IdentityService.cs) | Form POST and JSON access-token parsing | Identity authentication still uses its existing separate header/challenge contract |
| [Channel DI](../Niobium.Channel.Identity/DependencyModule.cs) and [Blazor DI](../Niobium.Channel.Identity.Blazor/DependencyModule.cs) | Candidate redirect/retry controls and browser hook | Native review found a redirect-policy composition defect; see release blockers below |

The middleware recognizes the configured access-token route, default `/token`. It requires POST and form content, rejects query parameters and ambiguous/unsupported forms, validates a registered public client and the exact HTTPS resource, then validates the assertion. It returns `access_token`, `issued_token_type`, `token_type` and `expires_in` as JSON. The former `Authorization` response header is not an exchange success contract. Responses carry `Cache-Control: no-store` and `Pragma: no-cache`.

## Generic exchange sequence - candidate, not Invoicing authorization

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

This diagram deliberately labels the existing generic role lookup. Identity's `AuthenticationDomain.IssueTokenAsync` passes its **application GUID** as the token builder's tenant argument and audience. The initial candidate uses that assertion identity in generic role lookup. It does not resolve an Invoicing biller or management group. Invoicing must supply its own authorized mapping before issuing business claims; do not treat the assertion's `GroupSid` as its management-group authority.

## Configuration

| Owner/options | Meaning |
| --- | --- |
| Platform `IDTokenAudience` | Exact lowercase D-format Identity application GUID used by the strict candidate validator |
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

The native client registration attempts to disable redirects and unsafe-method retry; Blazor sets the browser fetch redirect option to `error`. **Do not yet rely on the native redirect claim as a guarantee:** review found that host-wide shared redirect policy can override the candidate's direct handler callback. Fix that through the shared policy mechanism and test composition. A direct `IdentityService` construction also needs a correctly configured transport. Do not use the existing default Channel authenticator's process-wide saved-token state for a multi-user server login transaction.

## Release and adoption gates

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

Read [package upgrades](package-upgrades.md) and [PR approval handoff](pr-approval-handoff.md). The inspected publication workflow still uses a `4.2` base version. A new breaking version and affected-consumer inventory must be settled before publishing; this documentation does not change the workflow or invent an available package version. Include transitive dependent packages and verify actual feed availability and resolved graphs before consumer adoption.

The initial candidate at `20ce75b5d05b50e8afbd943d2ecbf468eaf0f560` failed [Publish run 48725472887](https://github.com/niobium-nz/Niobium/actions/runs/48725472887) during restore due to package vulnerability audit errors. Build and platform tests did not execute. Native review also found RSA verification-provider lifetime and redirect-policy issues. The [review ledger](authentication-redesign-review.md) records these as open requirements, not fixed behavior. Do not suppress audit checks or mark review threads resolved through documentation alone.
