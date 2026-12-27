# Niobium.Platform.Identity

Platform Identity registers bearer parsing, application exchange, role and entitlement evaluation, and resource-token issuance. The standalone Identity service owns user authentication.

## Getting started

```sh
dotnet add package Niobium.Platform.Identity
```

```csharp
using Niobium.Platform.Identity;

var builder = WebApplication.CreateBuilder(args);
builder.AddIdentity();
// Register a repository backend and any required grant controls before Build.
var app = builder.Build();
app.UsePlatformIdentity();
```

For ASP.NET Core, bind `IdentityServiceOptions` on the host. For Functions, install `UsePlatformIdentity` on the middleware host and register the corresponding routes. Supply explicit issuer and audience settings, the assertion verification key, server signing secret, registered public client IDs and exact exchange resource. Configure the Role and Entitlement stores. See the [exchange configuration guide](https://github.com/niobium-nz/Niobium/blob/main/docs/rfc8693-exchange.md).

The middleware can continue without an authenticated principal. Require explicit authorization for each protected operation. Direct resource grants also require an authorized control, issuer and backend rights.

## Opt-in authority-owned role provisioning

`AddEntitlementProvisioning` is a separate, explicit registration with an
enumerated canonical role allowlist. It installs no endpoint, no default policy
and grants nothing. A host must provide `IEntitlementProvisioningPolicy` that
checks the authenticated operator's **current** administrative authority for the
exact application, subject, role and operation, and the existing target's active
membership. The service independently parses the current application access
bearer using the existing authority, checks its exact application resource
and same group, and refuses self-assignment, unknown roles and missing policy. The unconditional
Identity default role is not a stored assignment and cannot be managed, including
if configuration later overlaps the allowlist.
Expose only through an explicitly protected server-side operator experience
with appropriate request protection and approval. Never accept an actor from
request JSON, or infer admin rights from email or ordinary sign-in.

The existing private Role record remains the issuance authority. The transient
RoleMembershipDomain owns fresh keyed conditional membership transitions;
RoleProvisioningIntentDomain owns private intent/receipt invariants and writes.
The service coordinates those separate rich domains and their explicit fence,
not repositories or raw persisted entities. Conditional merges inside the
domains preserve unrelated/legacy fields. A fresh read
returns membership and its opaque row version; absent row is null. Each change
has a unique operation ID and exact expected version. The private
RoleProvisioningOperation table durably records actor, target, intent and final
receipt. The service uses create-only intents, conditional Role create/update
and conditional receipts; no force replacement or deletion. The Role row's
last operation marker is checked against the completed ledger before a later
change. If the original actor loses authority, a different currently authorized
operator may call the separately policy-checked ReconcileAsync for the exact
existing target/role/operation. It can only conditionally finalize the durable
receipt after explicit matching Role marker and membership evidence; it never
writes Role. The original actor and separately recorded reconciler/timestamp
remain auditable. Missing or conflicting evidence remains held. A lost response, conflicting operation or incomplete receipt is held
or reconciled only by exact readback; do not blindly retry or overwrite.
Historical receipt replay does not imply current membership. The service does
not make already-issued application tokens expire instantly; a fresh token
reflects current authoritative membership, with existing token lifetime policy.

If the owning policy bases its administrative authority on a stored role, pass
a separate explicit actor-authority role allowlist as the second argument to
`AddEntitlementProvisioning`. These roles must not overlap the managed target
roles or the unconditional default role. The policy can inject
`ICurrentActorStoredRoleMembership` and check the expected signed actor's exact
configured role using a fresh Role-membership-domain read. A stale role claim
in an already issued token is not evidence of current stored authority. This
read-only capability neither enumerates other subjects nor defines or grants
administrator roles. The product still validates active actor and target
membership and the exact service/group policy; initial authority assignment
requires the separately authorized existing administrative process.

The host must provision the private RoleProvisioningOperation table and
least-privilege access through its reviewed environment process, use authoritative
uncached repositories, protect the private audit records and ensure this is the
only approved writer for managed membership. Existing unrelated roles and
entitlement descriptors remain unchanged. No new role grants, real-account
setup, production data change or token/session revocation is implied by
publishing this library. Validate synthetic TEST authority, exact policy,
concurrent conditional changes and uncertain receipt recovery before activation.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
