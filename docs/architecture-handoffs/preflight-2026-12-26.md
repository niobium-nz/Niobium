# Inactive consumer compatibility preflight (2026-12-26 NZDT)

This is **local-only candidate evidence**, not signed released-package acceptance.
Framework integration WIP [61d5af8](https://github.com/niobium-nz/Niobium/tree/61d5af82897592db689584affa3be4a880155a36), exact tree `947cd6f58584ec96defae5d5d71143d21cc54440` (combined #37–40 plus #41, 326/326 platform tests on verified source). Each independent framework PR's current head hosted build/test passes, but native review currently fails due to quota. No protected merge/publication yet.

A private local feed rebuilt all 43 framework packages with synthetic package version `5.1.0-archlocal.2` and corresponding CLR assembly version 5.1.0.0. Only temporary independent consumer checkouts use this version. Existing direct compatible net10 references were replaced coherently; restore used the local feed plus official NuGet, with the real existing external contracts. Consumer publish-on-build disabled for the synthetic preview to avoid generating a stable package with pre-release dependencies. Public release pipeline remains unchanged. None of these synthetic versions was pushed to consumer Git, published to a package service, deployed or used by active agents.

| Consumer / inspected source | Local build | Synthetic unit/integration fixture results | Remaining real release acceptance |
| --- | --- | --- | --- |
| Niobium.Identity 43f40fa | zero warnings/errors | 102/102, includes nine owned telemetry-disabled loopback Azurite table tests; explicitly mocked notification delivery | Published graph, actual host/review/CI; no flag/identity changes |
| Niobium.Notification 1bb2ab8 | zero warnings/errors | 292/292 Core fixture tests including delivery, submission, receipt and recovery contracts | Pinned real storage integration, hosted TEST, review and signed Contracts release |
| Niobium.AI.Agent.Driver dffb0b2 | zero errors, 17 obsolete McpToolBuilder API warnings | 181/181 Server fixtures, no live agent/gateway calls | Hosted integration and review; separately track obsolete gateway builder API if needed |
| Niobium.Store 1e705e5 | zero warnings/errors | 49/49 current Core fixtures | Current net10 solution hosted integration/review; legacy net8 projects not upgraded |

Totals 624 passed, no failed/skipped in these suites. Exact unchanged Identity baseline also passed 102/102. The first test-only package pack (archlocal.1) merely relabeled pre-existing binaries with CLR 1.0.0.0 and produced two Identity email-notification fixture failures; the correctly rebuilt assembly version archlocal.2 passed all 102. This difference is an isolated packaging-test artifact, not evidence of an application outage. Production remains unchanged.

## Higher-level Store dependencies and audit

Store's older Core graph still resolved `Niobium.Invoicing.Contracts` 2.0.15 -> Profile 4.0.60 -> Identity 4.0.60 -> IdentityModel 8.22.0 -> Microsoft.Bcl.Cryptography 10.0.2 even after changing direct framework references. Existing NuGet audit warns GHSA-jhxf-6qff-p2jg at build/restore. Invoicing maintainer confirmed real [Niobium.Invoicing.Contracts 2.0.121](https://www.nuget.org/packages/Niobium.Invoicing.Contracts/2.0.121) (net10, Profile 5.0.120 and Bcl.Cryptography 10.0.16). Upgrading this existing direct reference in the isolated Store checkout produces clean restore/build and its 49 tests pass. Both Store Core and Server now resolve Bcl.Cryptography 10.0.16 in the candidate graph. Notification Server candidate likewise resolves 10.0.16 and clean restore. This is verified dependency graph evidence only, not confirmation of current deployed packages or a published fix.

Store Core still resolves the published Profile/Identity 5.0.120 graph through 2.0.121, whereas Server resolves the synthetic Identity version through its framework adapters. When the real published framework versions and active Invoicing Contracts handoff are available, re-evaluate effective package constraints and use existing higher-level packages, not redundant low-level pins. Existing Notification.Contracts 2.0.7 in Store, 2.0.26 in Identity, remain separately versioned. Local build/fixture success is not deployed proof.

## Next work

1. Complete required protected review, exact-head CI, main release/signature and actual NuGet version confirmation; record dependencies from actual published metadata.
2. Run exact consumer restores and their repository-native reviewed delivery procedures. Current local scratch version must not be committed or represented as released.
3. For current Store net10 solution, include the verified existing direct 2.0.121 Invoicing.Contracts update if still current/compatible. Separate out-of-solution older net10 Host and legacy net8 Functions requires explicit supported target-version evidence; do not force changes onto inactive net8 projects.
4. Rerun actual TEST deployment/credential-free storage fixtures as defined by each repo. Local Azurite runs must disable its default telemetry and bind loopback only, preserving isolated synthetic data. No real email, order, payment, provider or production changes to validate this preflight.
