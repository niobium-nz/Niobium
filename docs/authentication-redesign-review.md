# Authentication redesign - repository coverage and review ledger

[Documentation index](README.md) | [Framework exchange guide](rfc8693-exchange.md)

> Historical review from 11 December 2026. The candidate and remaining-work tables describe that date. For shipped exchange behavior, later adoption and current sources, use the [exchange guide](rfc8693-exchange.md).

## Scope and evidence

This follow-up was requested after the first implementation created only [Niobium PR #10](https://github.com/niobium-nz/Niobium/pull/10). At its initial head `20ce75b5d05b50e8afbd943d2ecbf468eaf0f560`, the PR changed 16 files. Its documentation consisted of `docs/rfc8693-exchange.md` and a note in `docs/security-and-tokens.md`; there were no Mermaid design diagrams and no companion Identity or Invoicing documentation PRs from that change. It was a partial framework implementation, not delivery of the complete owner-approved multi-repository plan.

This ledger records a source/documentation review on 11 December 2026. It is not an independent approval, a penetration test, a deployment certificate or proof that every dependency has been restored. The latest PR checks/comments remain authoritative for subsequent changes.

## Documentation ownership and deliverables

| Repository | Documentation delivered by the follow-up | Runtime status |
| --- | --- | --- |
| Niobium | Expanded framework exchange/adoption guide, package and exchange diagrams, release dependency diagram, this review ledger and index links | Framework fixes are in PR #10, which tracks CI, review and publication |
| Niobium.Identity | [Canonical shared documentation](https://github.com/niobium-nz/Niobium.Identity/blob/201d1947196d2890d8a852dce75a2fce5d679d7f/docs/authentication/README.md), replacement README, architecture, assertion/challenge, Profile trust and rollout guides; [PR #3](https://github.com/niobium-nz/Niobium.Identity/pull/3) | Service hardening and package adoption not implemented by docs |
| Niobium.Invoicing | [Service OAuth design](https://github.com/niobium-nz/Niobium.Invoicing/blob/b89a303fe54a59b49189b5ca43982f72e43a542a/docs/authentication-and-mcp-oauth.md), migration checklist, existing-MCP supersession notice and index links | Authorization server, business mapping and customer Entra cutover not implemented by docs |

Identity owns the shared contract; consumers link to it rather than maintaining competing copies. Invoicing owns its static MCP registrations, scopes, biller/management-group authorization, service-owned UI and OAuth metadata. Framework docs explain only reusable components and adoption. One coherent PR in each repository is sufficient for this documentation package; source implementation can require further dependent PRs.

## Framework findings and downstream work

| Finding | Evidence | Fix or remaining work |
| --- | --- | --- |
| Initial framework restore failed auditing | [Run 48725472887](https://github.com/niobium-nz/Niobium/actions/runs/48725472887) reports NU1903 for Microsoft.Bcl.Cryptography 10.0.2 and Microsoft.Extensions.Validation 10.0.11 | Patched dependencies resolve at 10.0.16. The platform suite and restore pass locally with auditing enabled. |
| Short-lived RSA key could conflict with cached verification providers | [Native review finding](https://github.com/niobium-nz/Niobium/pull/10#discussion_r4883884908) on `PrincipalParser.ParseIdentityAssertionAsync` | IdentityModel gets public parameters and manages the verification key. A regression test validates the same assertion twice with the configured public key. |
| Host defaults overrode the native Identity redirect setting | [Native review finding](https://github.com/niobium-nz/Niobium/pull/10#discussion_r4883884930) on Channel registration | The native client uses the shared explicit-client policy. The platform suite verifies the typed client disables redirects with a host default that enables them. |
| Generic application identity is not Invoicing business authorization | Identity passes application GUID as audience/tenant argument; initial generic middleware reuses assertion IDs for role lookup | Implement service-owned Identity-subject-to-biller/group resolution; add cross-biller/group negative tests |
| Public generic exchange is narrower than the target service OAuth server | Candidate allows one resource and public-client list, rejects scope and non-exchange grants | Implement Invoicing's scoped grants, authorization-code dispatch, static client policy, protected login and code redemption separately |
| Existing callers depend on the legacy exchange | Identity and Invoicing use published 4.x packages | Release 5.0.0 as a complete dependency baseline. Adopt compatible published packages in the documented order. |

The historical PR recorded current-head CI, native review and independent approval separately. For current delivery follow the [agent-driven PR approval and release handoff](pr-approval-handoff.md). Framework publication precedes consumer upgrades and TEST rollout.

## Cross-repository acceptance map

| Owner requirement | Documentation location | Completion evidence still needed |
| --- | --- | --- |
| Identity stays headless; service owns interactive UI | Identity architecture and authentication contract; Invoicing OAuth design | Working service-owned login/challenge transaction, not just HTTP redirects |
| Reusable multiple integrations | Identity architecture/isolation diagram | Synthetic second integration fails cross-audience exchanges and cross-resource calls |
| RFC 8693 and correct assertion token type | Identity contract; framework exchange guide | Published compatible server/client versions and end-to-end form/JSON exchange |
| Static MCP clients, no separate consent UI | Invoicing client/scope sections | Exact callback validation and bounded service grants with actual client registration |
| Profile uses authorized workload trust | Identity Profile guide; Invoicing migration guide | Caller/tenant/resource/operation negative tests and no user-token forwarding |
| No customer Entra dependency after cutover | Invoicing design and superseded legacy setup notice | New OAuth path verified; legacy customer tokens rejected; workload paths preserved |
| Secure one-time OAuth codes | Invoicing transaction state diagram | Atomic distributed redemption, expiry, PKCE and concurrent replay tests |
| Complete coordinated delivery | Identity rollout guide and this ledger | Successful exact-head CI, review/approval, package publication, TEST and controlled production evidence |

## Validation evidence

The platform suite ran with the workspace .NET 10 SDK. Both new regression cases failed before the fixes and passed afterward. Consult PR #10 for the hosted build, review and package publication results. Consumer TEST and production validation follow their respective service changes.

Do not copy discovered credential material or sensitive operational values into this public ledger. Keep any private security remediation report separate. Documentation publication does not authorize credential use, secret rotation, production data changes or bypass of repository protection.
