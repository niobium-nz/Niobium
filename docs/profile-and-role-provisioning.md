# Profile authority and stored roles

[Identity and tokens](security-and-tokens.md) covers bearer validation. An application can require a profile before issuing a token. That decision belongs to its own domain. Profile creation and stored role assignment have different authorities and failure modes.

## Profile reads and first registration

<a id="rule-profile"></a>

<!-- rule:profile -->
Select the existing configured authority. Require fresh identity-bound successful reads. A received Profile GET 404 means absence, not permission to write; a 409 means conflict. Preserve business authorization, field naming, conditional creation and exact reconciliation of uncertain writes.
<!-- /rule -->

[Platform registration](../Niobium.Platform.Profile/DependencyModule.cs) uses client-token authentication by default. Select `AddProfile(useServicePrincipalAuthentication: true)` on the host for service-principal calls. [ProfileWorkloadTokenSource](../Niobium.Platform.Profile/ProfileWorkloadTokenSource.cs) binds the host, resource and credential to the container. An explicit `WorkloadIdentityClientId` selects a managed or federated workload identity and excludes developer, environment-secret and interactive fallbacks. Rebuild the host for authority changes. [Channel registration](../Niobium.Channel.Profile/DependencyModule.cs) supplies the client implementation.

Use `IProfileService<T>` for ordinary retrieval and merge. For decisions requiring authoritative state, use [IAuthoritativeProfileService<T>](../Niobium.Profile/IAuthoritativeProfileService.cs).

| Result or operation | Action |
| --- | --- |
| Found | Check the exact application, subject and required registration fields. |
| Missing | A received Profile GET HTTP 404 means absence regardless of body, legacy marker or cache headers. Assume the configured route is healthy; do not probe or treat absence as authorization. |
| Conflict, access denied, rejected, invalid or unavailable | Distinct outcomes. A received HTTP 409 means conflict; a stale/malformed successful response or no response cannot establish absence. |
| First creation | Use `CreateIfAbsentAsync` and the existing schema's field naming policy. The conditional request carries `If-None-Match: *`. |
| Conflict or uncertain write | Read back the exact identity and intended fields before continuing. A conflict alone cannot identify the writer. |

The [Identity #42 decision](https://github.com/niobium-nz/Niobium.Identity/issues/42#issuecomment-8143522130) is specifically a public Profile GET contract, not a raw storage SDK 404 rule. Migrate the shared client and downstream consumers before removing server markers. Preserve all existing business registration guards and conditional writes; a missing read alone cannot establish that an earlier write did not commit.

The [Profile guide](../Niobium.Profile/README.md#authoritative-profile-operations) records field casing, bounded transport and the two required browser setters. Check browser CORS header exposure separately. A missing setter makes the authoritative operation unavailable. Exercise [authority tests](../tests/Niobium.Platform.Tests/AuthoritativeProfileTests.cs) and [browser integration](../tests/Niobium.Platform.Tests/BrowserProfileOptionIntegrationTests.cs) before changing either path.

## Operator-managed roles

<a id="rule-roles"></a>

<!-- rule:roles -->
Require current operator and target eligibility for the exact application, subject, role and operation. Keep authority roles, managed roles and default roles separate. Fence each change with an expected version and durable intent. Reconcile receipts only against matching evidence.
<!-- /rule -->

[AddEntitlementProvisioning](../Niobium.Platform.Identity/EntitlementProvisioningRegistration.cs) installs services only. The host owns a protected operator surface, a current-authority policy and private uncached Role and RoleProvisioningOperation repositories. Keep canonical managed roles disjoint from actor authority roles and the unconditional default role. Deny self-assignment. Where policy depends on a stored actor role, check current membership using `ICurrentActorStoredRoleMembership`.

[RoleMembershipDomain](../Niobium.Platform.Identity/RoleMembershipDomain.cs) and [RoleProvisioningIntentDomain](../Niobium.Platform.Identity/RoleProvisioningIntentDomain.cs) coordinate through a durable operation ID, expected version, membership marker and receipt. Hold missing or conflicting evidence. A separately authorized reconciler can finalize the exact receipt after matching the membership and marker. Reconciliation cannot rewrite membership. Issued tokens retain their existing lifetime.

See the [full host obligations](../Niobium.Platform.Identity/README.md#opt-in-authority-owned-role-provisioning) and [provisioning tests](../tests/Niobium.Platform.Tests/EntitlementProvisioningTests.cs) for policy, concurrency and recovery. Library adoption grants no authority to change user data.
