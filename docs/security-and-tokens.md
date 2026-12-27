# Security, authentication and tokens

This guide describes the [inspected framework baseline](README.md#evidence-baseline). It distinguishes application authentication, authorization and backend credentials. A valid token is not, by itself, permission to operate on any tenant or record.

## Do not conflate token types

| Credential | Purpose | Validation/enforcement boundary |
| --- | --- | --- |
| Niobium ID token | Identity evidence presented to an application for access-token exchange | For v5 application-token exchange, `PrincipalParser.ParseIdentityAssertionAsync` validates the configured issuer, signed subject and exact selected application. Other legacy call sites are distinct. |
| Niobium application access token | Application principal, roles and entitlement claims | `PrincipalParser.ParseAsync` uses the application's symmetric secret, issuer and audience. Endpoint policy must still bind the principal to the requested action/resource. |
| Resource token | Delegated direct access to an Azure Table, Blob container or Service Bus queue | `IResourceControl` authorizes a grant; `ISignatureIssuer` signs a backend credential. The backend enforces that credential's scope. This is not another Niobium JWT. |
| Azure service-principal/managed-identity access token | Server-to-service authentication | Backend or target service policy. Not interchangeable with a Niobium application access token. |
| Invoicing invoice-link token | Possession-based access to one invoice's public HTML route | Invoicing's saved-token policy, separate from Niobium Identity and Azure SAS. |

The framework contains identity client/exchange support and token-building primitives. Installing `Niobium.Platform.Identity` does not deploy the central identity provider, its login endpoints, user database or operational policies. Those are outside the four-repository review.

## ID token to access token

The v5 application exchange uses form-encoded POST to `/token` and returns OAuth JSON with no-store, not an Authorization response header. The earlier GET/header dialect is historical; update both the published UI client and the host instead of restoring GET. See [the exchange guide, ownership decision and adoption gaps](rfc8693-exchange.md#one-service-endpoint-one-shared-exchange-implementation).

[AccessTokenMiddleware](../Niobium.Platform.Identity/AccessTokenMiddleware.cs) validates the assertion for the registered application, loads the default and assigned roles, evaluates the configured resource entitlement descriptors, groups their grants and calls `ITokenBuilder`. A descriptor describes a grant, not an authorization to issue a token. The [framework #21](https://github.com/niobium-nz/Niobium/issues/21) implementation was released as 5.0.120 and selects an application from a configured registry, distinguishes its external resource from the internal JWT audience and optionally evaluates one existing domain eligibility fact. It signs an application exchange-resource marker that scoped token endpoints must reject. See [configuration and package adoption](rfc8693-exchange.md#configured-application-selection-eligibility-and-token-purpose); the original 5.0.0 package does not contain these changes.

The [Role model](../Niobium.Platform.Identity/Role.cs) maps tenant to PartitionKey and user to RowKey. Roles are stored as a comma-separated string; its mutation methods uppercase assigned roles. Default-role and descriptor comparisons have their own casing behavior. Use a consistent role vocabulary and test the exact stored and configured strings. Do not assume all role matching is case-insensitive.

[BearerTokenBuilder](../Niobium.Platform.Identity/BearerTokenBuilder.cs) writes `Sid`, `GroupSid`, a `kid` claim, roles and entitlements. With `AccessTokenSecret`, it signs using HMAC-SHA256. Its alternative RSA/private-key path does not mean the ordinary access-token parser accepts RSA access tokens: that parser constructs a symmetric key. Use the builder and parser pair intentionally.

The multiple-role source correction uses a JSON string for one role and an array
for multiple roles; null/empty sequences omit the role claim. The validated
`ClaimsPrincipal` exposes each assigned role with its original spelling and casing.
This supports the normal default-role-plus-stored-role exchange without dropping
roles or adding authority. Endpoint action/tenant checks remain necessary.
[Token role tests](../tests/Niobium.Platform.Tests/TokenRoleTests.cs) verify zero,
one and multiple roles, the single-role wire shape, unassigned-role denial and
wrong issuer/audience/key rejection through the actual builder/parser pair.

Historical baseline: published `Niobium.Platform.Identity` 4.2.70 was independently reproduced failing
with two roles: its dictionary insertion uses the same claim key twice. A source
merge alone does not correct applications that still consume that package. Check the version actually consumed.

The old `DeliverToken` helper and the separately deployed Identity login/challenge flow do not define v5 application exchange. Browser callers must parse the JSON response and use the correct origin/CORS policy.

### Validation parameters and lifetime

For v5 exchange, [`ParseIdentityAssertionAsync`](../Niobium.Platform.Identity/PrincipalParser.cs) requires a signed, unexpired assertion from the configured issuer, one exact expected application audience, one user and a matching application claim; skew is one minute. The ordinary bearer parser is a separate path with five-minute skew and a required access-token audience. Do not use legacy parser defaults to infer the exchange contract.

[IdentityServiceOptions](../Niobium.Platform.Identity/IdentityServiceOptions.cs) defaults `TokenValidity` to eight hours. That is the token builder's configured lifetime, not a universal policy for tokens issued by a separately deployed identity provider. [Constants](../Niobium.Identity/Constants.cs) provide generic default issuer/audience strings; do not treat defaults as sufficient isolation between applications or environments.

The inspected parser normalizes parsing/validation failures to the framework authentication-required error. It does not query a role store or revocation service for every request. Roles and entitlements in an already-issued access token are a snapshot. Changing a database role is not evidence that an outstanding token or previously issued SAS was revoked.

Recommended configuration review: explicit issuer and audience, environment-specific secret/key ownership, verified signing algorithms, rotation and emergency-revocation procedures, acceptable lifetime/skew, and negative tests for tokens from another application. The current options `Validate()` is not a complete security configuration validator.

## Authentication middleware is not authorization middleware

<a id="rule-security"></a>

<!-- rule:security -->
Require a validated principal and bind tenant, subject, action and ownership before any side effect. Bearer middleware can continue without a principal. Keep assertions, application tokens, workload credentials and delegated grants distinct. Test wrong issuer, audience and tenant.
<!-- /rule -->

[BearerTokenMiddleware](../Niobium.Platform.Identity/BearerTokenMiddleware.cs) tries to parse an access token. On success it sets `HttpContext.User`; otherwise it still calls the next handler. [TryParseAsync](../Niobium.Platform.Identity/PrincipalParserExtensions.cs) returns null for missing/incorrect scheme or parsing failures.

Consequently, `UsePlatformIdentity()` does not make every endpoint private. For each protected operation:

1. Require the expected authenticated principal and claims.
2. Bind tenant and user identifiers to the requested operation; reject conflicting body/route identifiers.
3. Check roles, permissions and record ownership required for that operation.
4. Validate the command and only then invoke business work.

This is a development rule, not a new framework enforcement layer delivered by this documentation. UI `[Authorize]` and `AuthorizeRouteView` control presentation; they do not replace these server checks. A Functions `AuthorizationLevel.Anonymous` binding can intentionally rely on application authorization, but only when that check really exists. Function-key authorization is also a different boundary from end-user identity.

[Invoicing NewInvoice](https://github.com/niobium-nz/Niobium.Invoicing/blob/1d7bd30b848fa0592656e7ca4a9671603252b918/src/Niobium.Invoicing.Server/NewInvoice.cs) is a concrete example: it checks `Sid` and `GroupSid`, compares them with `BillerID` and `Tenant`, validates input, and then runs the issuance flow. This does not imply all its endpoints have the same policy; its HTML route deliberately uses an invoice-link token.

Store's CAPTCHA-backed public order path and Notification's public subscription/contact paths must be assessed as their own anonymous workflows. CAPTCHA is an abuse signal, not a tenant/user principal or proof of resource ownership.

## Resource grants and independent lifetimes

[ResourceTokenMiddleware](../Niobium.Platform.Identity/ResourceTokenMiddleware.cs) intercepts the configured `/rsas` path. It parses `type`, `resource`, and optional `partition` and `id`, validates the application access token, and calls the signature service. The client sends the access token in the Authorization header and reads a JSON `StorageSignature` response.

[SignatureService](../Niobium.Platform.Identity/SignatureService.cs) selects matching controls, takes the first non-null grant and requires a single matching issuer. No eligible control produces NotAcceptable; eligible controls returning no grant produce Forbidden; a missing issuer produces ServiceUnavailable. A control that throws can stop processing rather than simply allowing the next control to decide.

The service requests expiry at UTC now plus one day without clamping that time to the access token's expiration. The issuer returns the actual expiry, which can differ for [speech credentials](resource-access.md#speech-credentials). A local `start` variable is calculated but is not passed to the issuer. Do not infer a not-before or revocation policy from it. The response contains the signature, Unix-seconds expiry and granted `StorageControl`.

Resource issuance requires valid application authority at issuance time, but use of the resulting SAS is a separate backend operation. Design short, least-privilege grants and a revocation/rotation story appropriate to the backend; do not assume application logout invalidates an issued SAS. See [resource access](resource-access.md) for exact Table, Blob and queue scope behavior.

## Client-side token state

[DefaultAuthenticator](../Niobium.Channel.Identity/DefaultAuthenticator.cs) decodes tokens using `JsonWebToken`, checks token times, and can exchange a still-valid ID token for another access token. This is not server-side cryptographic token validation or a demonstrated refresh-token rotation protocol. Server endpoints must validate independently.

Resource signatures are cached by type, resource, partition and row in an instance dictionary, with expiry checks. The base implementation still contains static saved ID/access token strings and uses a static empty-token dictionary as its default. A valid cached JWT or unexpired signature can satisfy an acquisition without a fresh issuer call. These lifetimes do not establish independent principals, tenants or hosts. Do not adopt this base implementation in a shared multi-user server without an isolation design and tests.

[LocalStorageAuthenticator](../Niobium.Channel.Identity.Blazor/LocalStorageAuthenticator.cs) persists ID/access tokens and resource signatures through JavaScript using `idToken`, `accessToken` and `resourceTokens` keys. Recommended practice: treat that storage as credential-bearing client state, prevent untrusted script execution, review shared-origin applications, and test account switching. Browser display state is not authorization evidence.

Current initialization restores a session only with a saved Identity assertion. Without it the client clears orphaned grants. Explicit logout clears in-memory bearer and signature state even for a non-remembered session. [Verified client tests](../tests/Niobium.Platform.Tests/VerifiedEmailClientTests.cs) cover renewal, reopening and logout. Check account switching and the actual storage implementation separately. Local cleanup cannot revoke credentials already issued to another client.

## Service-to-service identity and messages

Invoicing registers `AddProfile(useServicePrincipalAuthentication: true)`. The [Profile workload token source](../Niobium.Platform.Profile/ProfileWorkloadTokenSource.cs) binds the credential to the configured host and resource and uses `DefaultAzureCredential` to obtain a token for `api://{ProfileAppID}/.default`. That outbound profile credential is separate from the incoming Niobium access token and from the application's Azure storage identity configuration.

The messaging broker can copy an available application access token into a message's Authorization property. Copying or deserializing that property does not validate it. Consumers must either explicitly validate a delegated principal or rely on a documented private-producer trust boundary. The inspected Invoicing command consumer uses the latter. See [messaging](messaging.md) for delayed-token expiry, sender permissions and settlement implications.

## Invoice-link capabilities are application-specific

[Invoicing InvoiceDomain](https://github.com/niobium-nz/Niobium.Invoicing/blob/1d7bd30b848fa0592656e7ca4a9671603252b918/src/Niobium.Invoicing.Core/Domains/InvoiceDomain.cs) persists a link token before notification enqueue, reuses an existing saved token, and checks the saved token for HTML rendering. The public HTML endpoint does not require a recipient account. The inspected rendering path does not establish a token expiry policy.

Changing the generation secret does not by itself invalidate already saved links. Keep these link tokens out of logs, referrers, analytics and unrelated messages. Define expiry/revocation and sharing expectations in the application. Do not reuse the token as a Niobium access token or Azure SAS.

## Source-level limitations that must remain visible

These observations distinguish published behavior, scoped source corrections and
remaining follow-ups; they do not establish completed consumer hardening:

- Published 4.2.70 used a repeated dictionary key for multiple roles and could fail token issuance. Later verified 5.x releases include the correction; older installed packages remain affected. Verify the consumer's resolved graph and multi-role behavior before relying on it; do not remove intended roles as a workaround.
- The current access-token parser refuses a blank audience, and current Identity assertion exchange requires an explicit issuer and exact canonical application audience. The separate legacy generic ID parser can omit audience validation when its audience is blank. Test wrong-audience rejection and required options on each actual path rather than relying on generic defaults.
- Resource grants can outlive the access token; claims and grants have no per-request revocation lookup in the inspected paths.
- The authenticator's static saved token state still needs principal isolation and logout/account-switch tests. The historical Table/Blob/Service Bus adapter caches have since been replaced in source by [per-host configured client lifetimes and operation-owned delegated clients](storage-client-lifetimes.md) and [operation-owned messaging clients](messaging.md#azure-service-bus-client-lifetime-and-delegated-authority). Verify actual published consumers and deployment behavior; do not treat cache fixes as user-session isolation.
- The v5 application exchange strictly requires POST/form and emits no-store OAuth JSON. It rejects query parameters, repeated form fields, Authorization headers and the specified unsupported credential, actor, audience, scope and ownership parameters. An unrecognized single-valued extension field is not generally rejected and does not supply authority. The separate resource-token endpoint, placeholder bindings, issuer `/auth` behavior and edge abuse/rate policy have their own checks; do not transfer the exchange's guarantees to another protocol.

Use [security review and known limitations](security-review-checklist.md) to turn these observations into scoped implementation work. Do not describe this source review as a production security certification.
