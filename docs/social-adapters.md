# Social feeds, WhatsApp sessions and delivery

Read the [capability decision](capability-contracts.md) before introducing a provider. The [SNS matrix](../Niobium.SNS/README.md) distinguishes public feed polling, inbound decoding, image download and sending. The host chooses the authorized account and endpoint. Ordinary application flows use only supported shared interfaces.

## Public Facebook Pages

<a id="rule-facebook"></a>

<!-- rule:facebook -->
Choose the provider at composition. Verify and persist the Page ID, deduplicate by Page and outer publication ID, and bound every poll. Keep cursors transient and media handles on their originating reader. Preserve stored IDs across provider changes.
<!-- /rule -->

[AddFacebookSocialFeed](../Niobium.SNS.Facebook/DependencyModule.cs) selects ScrapeCreators or LurkAPI explicitly. A native host can use `AddFacebookPageReader`. Existing [ScrapeCreators-only clients](../Niobium.Facebook.ScrapeCreators/README.md) keep their own registration. Verify the Page on onboarding, persist the numeric identity and use `ReadByIdAsync` for polling. Keep polling bounded and credentials off media requests.

Use the outer publication timestamp and Page author. Preserve photo order and use the originating reader for media. Missing timestamps and unsupported attachments need explicit handling. Before switching providers compare a bounded sample of stored IDs with current [Page results](../Niobium.SNS.Facebook/README.md). Keep prior deduplication records.

## WAHA runtime and acceptance

<a id="rule-waha"></a>

<!-- rule:waha -->
Keep each WAHA role on its own private runtime, credentials and session volume. Verify runtime, account, state and authorized group. Protect QR and media. A matching receipt establishes provider acceptance only. Reconcile uncertain sends before any further action.
<!-- /rule -->

[Register](../Niobium.WhatsApp.Waha/DependencyModule.cs) `AddWahaSocialReader` or `AddWahaSocialSender` for neutral flows in the corresponding role's host. The native [WAHA guide](../Niobium.WhatsApp.Waha/README.md) covers pinned NOWEB 2026.11.1, IPv4 loopback, session transitions, QR privacy and media limits. Protect keys, session volumes and the operator's QR response. Never pair or replace a runtime based on a missing response.

A receipt verifies the expected group, sender direction and provider ID. Persist its schema-tagged digest with the exact operation. A lost response can still mean a submitted message. Never infer a new send is safe from a missing receipt.

### Reader identity and retained messages

<a id="rule-history"></a>

<!-- rule:history -->
Opt into bounded history only on its owning role. Verify exact account and group, and require a known receipt digest for outbound evidence. Empty pages cannot prove absence. Never infer delivery from body or timestamp or recover missing media from captions.
<!-- /rule -->

`IWahaReaderSessionEvidence` is an optional capability on the owning reader. It checks exact account identity around a stable state observation. A QR requirement without account metadata leaves identity unverified. Treat a changed account or state as unavailable.

Use `AddWahaRetainedReaderHistory` for bounded inbound text or `AddWahaRetainedTargetHistory` for one known outbound identity. Keep these optional registrations on their respective owners. Disable media download and leave unresolved media unresolved. A partial, empty or short page cannot establish complete history or prove an earlier submission failed.

### Group administration

<a id="rule-admin"></a>

<!-- rule:admin -->
Isolate group administration. Verify current operator authority, account, group and exact participant IDs. Limit mutations to separately authorized approvals or removals. Reconcile unknown per-participant results without automatic retries.
<!-- /rule -->

Use a separately owned `AddWahaGroupAdmin` runtime. Verify the exact group, current administrator and participants before any authorized operation. Approval and removal return per-participant evidence. Treat missing or ambiguous results as unknown and reconcile each independently. Do not equate an opaque LID with a phone alias.

### Existing-link invitations

<a id="rule-invitations"></a>

<!-- rule:invitations -->
Require a dedicated owning slot and fresh administrator, membership, exact contact and approved link evidence. Recheck independent durable authorization immediately before the single fixed private submission. Hold uncertain outcomes without retry.
<!-- /rule -->

`AddWahaExistingLinkInvitation` requires a dedicated configured slot. The [registration guards](../tests/Niobium.Platform.Tests/WahaUnifiedCapabilityTests.cs) keep invitation and administration separate from ordinary reader, sender and history clients. Existing group links can be forwarded. The invitation cannot establish delivery, membership or recipient-specific access.

## Historical provider investigations

These [history](development/waha-retained-history.md), [invitation](development/waha-existing-link-invitation.md), [combined registration](development/waha-history-invitation-unified.md) and [reader observation](development/waha-reader-session-evidence.md) notes preserve pinned provider sources, original candidate status and offline results. The capabilities now exist in this source tree. Check the [released package](package-upgrades.md), consumer guard and separate authorization before any live use. Fixture results establish neither account permissions nor deployment.
