# Profile authority and stored roles

[Identity and tokens](security-and-tokens.md) covers bearer validation. An application can require a profile before issuing a token. That decision belongs to its own domain. Profile creation and stored role assignment have different authorities and failure modes.

## Profile reads and first registration

<a id="rule-profile"></a>

<!-- rule:profile -->
Select the correct workload or client authority. Require fresh identity-bound evidence for registration. Only explicit authoritative absence permits conditional first creation. Preserve field naming and reconcile conflicts or uncertain writes by exact readback.
<!-- /rule -->

[Platform registration](../Niobium.Platform.Profile/DependencyModule.cs) uses client-token authentication by default. Select `AddProfile(useServicePrincipalAuthentication: true)` on the host for service-principal calls. [ProfileWorkloadTokenSource](../Niobium.Platform.Profile/ProfileWorkloadTokenSource.cs) binds the host, resource and credential to the container. An explicit `WorkloadIdentityClientId` selects a managed or federated workload identity and excludes developer, environment-secret and interactive fallbacks. Rebuild the host for authority changes. [Channel registration](../Niobium.Channel.Profile/DependencyModule.cs) supplies the client implementation.

Use `IProfileService<T>` for ordinary retrieval and merge. For decisions requiring authoritative state, use [IAuthoritativeProfileService<T>](../Niobium.Profile/IAuthoritativeProfileService.cs).

| Result or operation | Action |
| --- | --- |
| Found | Check the exact application, subject and required registration fields. |
| Missing | Require the authority's explicit absence marker and fresh response. Only this result can justify starting first registration. |
| Access denied, rejected, ambiguous or unavailable | Stop. A bare 404, a stale response and duplicate logical field names cannot establish absence. |
| First creation | Use `CreateIfAbsentAsync` and the existing schema's field naming policy. The conditional request carries `If-None-Match: *`. |
| Conflict or uncertain write | Read back the exact identity and intended fields before continuing. A conflict alone cannot identify the writer. |

The [Profile guide](../Niobium.Profile/README.md#authoritative-profile-operations) records field casing, bounded transport and the two required browser setters. Check browser CORS header exposure separately. A missing setter makes the authoritative operation unavailable. Exercise [authority tests](../tests/Niobium.Platform.Tests/AuthoritativeProfileTests.cs) and [browser integration](../tests/Niobium.Platform.Tests/BrowserProfileOptionIntegrationTests.cs) before changing either path.

## Operator-managed roles

<a id="rule-roles"></a>

<!-- rule:roles -->
Require current operator and target eligibility for the exact application, subject, role and operation. Keep authority roles, managed roles and default roles separate. Fence each change with an expected version and durable intent. Reconcile receipts only against matching evidence.
<!-- /rule -->

[AddEntitlementProvisioning](../Niobium.Platform.Identity/EntitlementProvisioningRegistration.cs) installs services only. The host owns a protected operator surface, a current-authority policy and private uncached Role and RoleProvisioningOperation repositories. Keep canonical managed roles disjoint from actor authority roles and the unconditional default role. Deny self-assignment. Where policy depends on a stored actor role, check current membership using `ICurrentActorStoredRoleMembership`.

[RoleMembershipDomain](../Niobium.Platform.Identity/RoleMembershipDomain.cs) and [RoleProvisioningIntentDomain](../Niobium.Platform.Identity/RoleProvisioningIntentDomain.cs) coordinate through a durable operation ID, expected version, membership marker and receipt. Hold missing or conflicting evidence. A separately authorized reconciler can finalize the exact receipt after matching the membership and marker. Reconciliation cannot rewrite membership. Issued tokens retain their existing lifetime.

See the [full host obligations](../Niobium.Platform.Identity/README.md#opt-in-authority-owned-role-provisioning) and [provisioning tests](../tests/Niobium.Platform.Tests/EntitlementProvisioningTests.cs) for policy, concurrency and recovery. Library adoption grants no authority to change user data.
