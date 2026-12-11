# Authentication redesign - repository coverage and review ledger

[Documentation index](README.md) | [Framework exchange guide](rfc8693-exchange.md)

## Scope and evidence

This follow-up was requested after the first implementation created only [Niobium PR #10](https://github.com/niobium-nz/Niobium/pull/10). At its initial head `20ce75b5d05b50e8afbd943d2ecbf468eaf0f560`, the PR changed 16 files. Its documentation consisted of `docs/rfc8693-exchange.md` and a note in `docs/security-and-tokens.md`; there were no Mermaid design diagrams and no companion Identity or Invoicing documentation PRs from that change. It was a partial framework implementation, not delivery of the complete owner-approved multi-repository plan.

This ledger records a source/documentation review on 11 December 2026. It is not an independent approval, a penetration test, a deployment certificate or proof that every dependency has been restored. The latest PR checks/comments remain authoritative for subsequent changes.

## Documentation ownership and deliverables

| Repository | Documentation delivered by the follow-up | Runtime status |
| --- | --- | --- |
| Niobium | Expanded framework exchange/adoption guide, package and exchange diagrams, release dependency diagram, this review ledger and index links | Original framework candidate remains subject to code fixes and verified CI |
| Niobium.Identity | [Canonical shared documentation](https://github.com/niobium-nz/Niobium.Identity/blob/201d1947196d2890d8a852dce75a2fce5d679d7f/docs/authentication/README.md), replacement README, architecture, assertion/challenge, Profile trust and rollout guides; [PR #3](https://github.com/niobium-nz/Niobium.Identity/pull/3) | Service hardening and package adoption not implemented by docs |
| Niobium.Invoicing | [Service OAuth design](https://github.com/niobium-nz/Niobium.Invoicing/blob/b89a303fe54a59b49189b5ca43982f72e43a542a/docs/authentication-and-mcp-oauth.md), migration checklist, existing-MCP supersession notice and index links | Authorization server, business mapping and customer Entra cutover not implemented by docs |

Identity owns the shared contract; consumers link to it rather than maintaining competing copies. Invoicing owns its static MCP registrations, scopes, biller/management-group authorization, service-owned UI and OAuth metadata. Framework docs explain only reusable components and adoption. One coherent PR in each repository is sufficient for this documentation package; source implementation can require further dependent PRs.

## Findings that prevent treating PR #10 as release-ready

| Finding | Evidence | Required resolution |
| --- | --- | --- |
| Framework verification never reached build/tests | [Run 48725472887](https://github.com/niobium-nz/Niobium/actions/runs/48725472887) failed at restore; log reports NU1903 for Microsoft.Bcl.Cryptography 10.0.2 and Microsoft.Extensions.Validation 10.0.11 | Review and remediate the actual dependency graph; rerun current-head CI without suppressing vulnerability auditing |
| Short-lived RSA key can conflict with cached verification providers | [Native review finding](https://github.com/niobium-nz/Niobium/pull/10#discussion_r4883884908) on `PrincipalParser.ParseIdentityAssertionAsync` | Fix key/provider lifetime and prove sequential/repeated validation with the same configured key |
| Redirect protection does not compose with shared host policy | [Native review finding](https://github.com/niobium-nz/Niobium/pull/10#discussion_r4883884930) on Channel registration; shared policy is in `Niobium.Platform/IHttpClientBuilderExtensions.cs` | Use the shared explicit-client policy and test a host default that allows redirects; assert token POST is not forwarded |
| Generic application identity is not Invoicing business authorization | Identity passes application GUID as audience/tenant argument; initial generic middleware reuses assertion IDs for role lookup | Implement service-owned Identity-subject-to-biller/group resolution; add cross-biller/group negative tests |
| Public generic exchange is narrower than the target service OAuth server | Candidate allows one resource and public-client list, rejects scope and non-exchange grants | Implement Invoicing's scoped grants, authorization-code dispatch, static client policy, protected login and code redemption separately |
| Breaking-release coordination is not implemented | Existing publish base remains 4.2; Identity and Invoicing consume different package generations | Settle release version, inventory consumers and update compatible published packages in the approved order |

These findings are recorded, not resolved by the documentation commit. Keep the original code-review threads open until a real fix and verification exist. Do not submit an approval from the implementation session or treat a requested reviewer as a recorded current-head approval.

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

## Validation limits

The follow-up edits documentation only. Source baselines and the existing PR diff, CI jobs/logs and review comments were inspected through the GitHub connector. The local chat container has no .NET SDK and direct GitHub clone failed because DNS resolution was unavailable. No local compile/test result is claimed. Mermaid diagrams are source in Markdown; diagram presence and intended transitions are reviewable independently of runtime implementation.

Do not copy discovered credential material or sensitive operational values into this public ledger. Keep any private security remediation report separate. Documentation publication does not authorize credential use, secret rotation, production data changes or bypass of repository protection.
