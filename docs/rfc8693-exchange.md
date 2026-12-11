# RFC 8693 token exchange: framework breaking-change candidate

This change replaces the generic service access-token GET/Authorization-header
exchange with a POST containing an application/x-www-form-urlencoded RFC 8693
request. Identity authentication and resource-token issuance are not the exchange
protocol. The central Identity service remains headless. Canonical integration
and deployment documentation belongs in Niobium.Identity once the service adopts
this release.

## Current assertion contract

The inspected Identity service (1b9ca0103e583fa0a667f0bdb38251b85820dcf6)
calls ITokenBuilder.BuildAsync with the application GUID as both GroupSid and
JWT audience and the user GUID as Sid. The assertion is a proprietary JWT,
not an OpenID Connect ID token. The exchange uses
urn:ietf:params:oauth:token-type:jwt. Validate the configured Identity issuer,
RSA-SHA256 signature, lifetime (one-minute skew), a single exact application
audience, and unique matching application and user claims. No blank audience
or multi-application assertion is accepted by the new exchange validator.

## Configuration and boundaries

* Platform IdentityServiceOptions.IDTokenAudience: exact lowercase D-format
  Identity application GUID. IDTokenIssuer and IDTokenPublicKey must match the
  Identity deployment.
* Platform IdentityServiceOptions.AccessTokenAudience: explicit service HTTPS
  resource identifier. AccessTokenIssuer and the symmetric signing secret must
  be service/environment-specific.
* Platform IdentityServiceOptions.TokenExchangeClientIds: nonempty list of
  explicitly registered public integration IDs. No implicit registrations.
* Channel IdentityServiceOptions.App and TokenExchangeClientId: the registered
  public client ID defaults to the application's GUID. AccessTokenAudience must
  be the exact service resource.
* No confidential client authentication is implemented by this generic public
  endpoint. A public client ID identifies a registration; it is not proof of
  possession. A confidential integration needs service-owned client
  authentication and authorization policy.
* Existing generic role/entitlement access-token issuance does not interpret
  arbitrary OAuth scopes. Requests specifying scope are rejected rather than
  issuing broader grants. MCP authorization-code flow, resource and scopes must
  be owned and enforced separately by Invoicing.
* Identity assertions remain reusable during their validated lifetime for the
  existing application refresh flow. No one-time assertion or jti contract is
  claimed. OAuth authorization codes need independent atomic one-time redemption.

The existing configured access-token route (default /token) remains configurable.
Consumers must change their Functions bindings to POST and fail closed if
middleware does not intercept the route. The channel reads access_token,
issued_token_type, token_type and expires_in from the JSON response; the old
Authorization response header is not accepted. Token responses use no-store
and no-cache; GET is rejected. Native channel DI disables automatic redirects
and unsafe-method retry; the Blazor integration sets fetch redirect=error.
Direct construction of IdentityService must supply an equivalently configured
HttpClient. Browser applications must use the browser registration hook.

## Release gates

This is a coordinated breaking protocol change, not a production cutover.
Existing consumer packages and GET routes are unchanged until they adopt a
reviewed published version. Do not publish/upgrade piecemeal, invent production
client IDs or configure test credentials in source. Framework PR CI must run
the mandatory platform test project. Before publishing, settle the breaking
release version and inventory every affected consumer, not just Invoicing.

Remaining service work: Identity issuer/assertion signing and key rotation
configuration, Profile authorized-workload caller enforcement, multi-integration
documentation, Invoicing's static MCP registrations and authorization server,
transaction-bound login and PKCE, distributed one-time codes, resource-restricted
scope-aware MCP tokens, Functions route changes, and test-environment and real
MCP client verification. Never forward an Invoicing end-user token to Identity
Profile or use the generic Channel authenticator singleton for a multi-user
server-side login transaction.
