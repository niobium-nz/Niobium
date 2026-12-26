# Niobium.Platform.Identity

Niobium.Platform.Identity provides abstractions, dependency injection modules, and helpers for integrating identity and access management into .NET applications. It enables secure authentication, role management, and entitlement checks for business apps.

## What is this project about?
- Defines interfaces and services for identity, authentication, and authorization.
- Provides DI modules for registering identity services and configuration.
- Supports role-based access control and entitlement management.
- Used by consumer projects to standardize and secure identity integration.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:
dotnet add package Niobium.Platform.Identity
### 2. Register Identity Services in Dependency Injection
In your application's startup or DI configuration:
using Niobium.Platform.Identity;

builder.Services.AddPlatformIdentity(options =>
{
    options.DefaultRole = "User";
    // Configure additional options as needed
});
### 3. Use Identity Services in Your Application
using Niobium.Platform.Identity;

public class MyService
{
    private readonly IIdentityService _identityService;
    public MyService(IIdentityService identityService)
    {
        _identityService = identityService;
    }
    // Use _identityService for authentication, role checks, etc.
}
## Contributing

Contributions are welcome! To contribute:
1. Fork the repository
2. Create a feature branch
3. Make your changes with clear commit messages
4. Submit a pull request

Please ensure your code follows the existing style and includes appropriate tests and documentation.

## License

This project is licensed under the MIT License. See the [LICENSE](LICENSE) file for details.

### Opt-in authority-owned role provisioning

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
