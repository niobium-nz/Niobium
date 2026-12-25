# Inactive consumer adoption checkpoint — December 26, 2026

Framework goal is complete: all 13 framework issues closed, zero open
framework PRs, current signed 43-package matrix in [signed release](signed-release-2026-12-26.md).
Wen also requested that inactive consumers be updated. Each candidate is
preserved remotely and compiled against actual signed public dependencies,
without private synthetic package references.

| Consumer | Exact remote feature | Actual verification | Delivery state at checkpoint |
|---|---|---|---|
| Identity | [PR #26](https://github.com/niobium-nz/Niobium.Identity/pull/26), [8e353d1c](https://github.com/niobium-nz/Niobium.Identity/commit/8e353d1c323fec888c97304ec98c88bca5286a9a) | Full Release clean, 102/102 local tests (real loopback Azurite). Hosted [verify](https://github.com/niobium-nz/Niobium.Identity/actions/runs/51800630341) and [TEST deployment](https://github.com/niobium-nz/Niobium.Identity/actions/runs/51800630364) passed. Independent source review clean. | Native review initial and explicit retry both returned quota error [receipt](https://github.com/niobium-nz/Niobium.Identity/pull/26#issuecomment-8068988344). No formal approval or merge; needs native recovery or exact separately authorized alternative. |
| AI Agent Driver | [3bd0c14e](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/commit/3bd0c14e7874bcb689946b6e60628796a1cb7320) | Actual Release build 0 errors, existing 17 obsolete MCP overload warnings; 181/181 local server tests. Hosted [51802541255](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/actions/runs/51802541255) all 181 server and 11 integration tests passed. | Existing Azure TEST Publish succeeded; dedicated app-only health verifier login failed AADSTS700016. [Issue #24](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/issues/24) records exact evidence and required owner-approved correction. Candidate and trusted deployed verification incomplete, PROD skipped. Hold PR readiness until fixed. |
| Notification | [08935f40](https://github.com/niobium-nz/Niobium.Notification/commit/08935f40a35d2d781dbf43868a97a6beb180117d) | Release solution/storage-test builds clean, 292/292 core and 22/22 real loopback storage tests. Updated older reflective fixture to seed per-host cache only, current framework real repository I/O. [Hosted pinned storage 51804278897](https://github.com/niobium-nz/Niobium.Notification/actions/runs/51804278897) all 22 executed/passed, none skipped. | [Azure TEST 51804278918](https://github.com/niobium-nz/Niobium.Notification/actions/runs/51804278918) local job success, deployed fixture still running. No PR or merge before exact successful feature proof. |
| Store | [5b697125](https://github.com/niobium-nz/Niobium.Store/commit/5b69712562a0882fc90b0e159342e50662f0cc9a) | Release solution and separate Web Host both 0 warnings/errors, 49/49 core. Verified signed Invoicing.Contracts 2.0.121, actual Microsoft.Bcl.Cryptography 10.0.16 with zero restore warnings instead of earlier vulnerable 10.0.2. | [Azure TEST 51805562366](https://github.com/niobium-nz/Niobium.Store/actions/runs/51805562366) triggered, not yet verified. |

Each branch is `feature/framework-contracts-2026-12` and the source proof is in
`docs/framework-package-upgrade-2026-12.md` in the consumer candidate.
Current collaborator permission for independent reviewer 5he11 is **write**
in all four repositories; no permission increase required.

Only the four framework PRs #37–40 received the owner's temporary native-review
alternative. Do not imply that exception for other repository PRs. Once exact
feature workflows and reviews are ready, obtain any separate explicit owner
decision if the native service still cannot review. Never change required checks,
approval identity, security scope or PROD settings to work around a blocker.
Resume from the exact preserved heads and verify current main ancestry before
any normal merge and subsequent read-only production verification.

## Latest gating update — 04:27 NZDT

The Notification and Store feature workflows are now terminal successful.
All three exact ready consumer PRs have current feature/TEST verification,
independent source reviews with no material findings, and a genuine eligible
5he11 reviewer assigned. Native reviews failed from the actual quota service;
one explicit retry for each exact current head also failed. Do not replace
these gates without specific authorization for these PRs.

| Ready PR | Exact head | Successful hosted evidence | Native retry failure |
|---|---|---|---|
| [Identity #26](https://github.com/niobium-nz/Niobium.Identity/pull/26) | 8e353d1c323fec888c97304ec98c88bca5286a9a | [verify](https://github.com/niobium-nz/Niobium.Identity/actions/runs/51800630341), [TEST](https://github.com/niobium-nz/Niobium.Identity/actions/runs/51800630364) | [8068988344](https://github.com/niobium-nz/Niobium.Identity/pull/26#issuecomment-8068988344) |
| [Notification #22](https://github.com/niobium-nz/Niobium.Notification/pull/22) | 08935f40a35d2d781dbf43868a97a6beb180117d | [storage](https://github.com/niobium-nz/Niobium.Notification/actions/runs/51804278897), [TEST + trusted](https://github.com/niobium-nz/Niobium.Notification/actions/runs/51804278918), successful Test deployment verified status | [8069727211](https://github.com/niobium-nz/Niobium.Notification/pull/22#issuecomment-8069727211) |
| [Store #7](https://github.com/niobium-nz/Niobium.Store/pull/7) | 5b69712562a0882fc90b0e159342e50662f0cc9a | [build + deployed TEST](https://github.com/niobium-nz/Niobium.Store/actions/runs/51805562366) | [8069790591](https://github.com/niobium-nz/Niobium.Store/pull/7#issuecomment-8069790591) |

PROD jobs were skipped on feature runs. No formal approvals or consumer merges
have occurred. Once successful native reviews return, or the owner explicitly
allows the independent alternative for exactly these three PRs, request fresh
formal current-head independent approvals from the separate reviewer, verify
all repository protection/check/readiness and current base ancestry gates,
then follow ordinary reviewed merges and observe exact PROD read-only checks
and publication as required by each repository. Do not modify protection rules.

**Driver remains a separate infrastructure gate**, not a review-only issue.
Feature 3bd0c14e is remotely preserved; signed framework adoption compiled and
all 181 + 11 hosted tests passed. Fix app-only health verifier issue #24 with
explicit authorized tenant configuration first; keep existing auth-required
policy and rerun the exact feature deployment through candidate and trusted
verification. No PR eligible for merge until this passes.

No additional independent source changes are pending. All exact candidates,
review evidence and blockers above are preserved remotely.
