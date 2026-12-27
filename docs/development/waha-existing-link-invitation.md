# Dedicated existing-link invitation capability (source candidate)

> Historical source review. For current registrations and authority boundaries, see [social adapters](../social-adapters.md). Release and live acceptance require separate evidence.

Based on framework [91c778](https://github.com/niobium-nz/Niobium/commit/91c778f1e0bcf6a176ed6393b822bcc1b9cdd2b4).
WAHA NOWEB 2026.11.1 exact [985aa2d source](https://github.com/devlikeapro/waha/tree/985aa2de9cadd2eb9320418b669da98ed69fba30).

Verified provider surface:
- [GET contacts/check-exists](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/api/contacts.controller.ts#L62-L69)
  uses the exact phone and selected session; [NOWEB result](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/core/engines/noweb/session.noweb.core.ts#L1115-L1127)
  returns numberExists and normalized chatId. It does not prove a PN alias
  for a LID-only result. Only an exact positive matching phone JID is eligible.
- [GET group invite-code](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/api/groups.controller.ts#L475-L499)
  returns a string; [NOWEB reads](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/core/engines/noweb/session.noweb.core.ts#L2409-L2417)
  without rotation. The parser accepts only bounded code-character strings
  (JSON string or plain string response); HTTP representation is exercised
  synthetically, not against an actual account. No revoke endpoint is used.
- [Participants v2](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/api/groups.controller.ts#L515-L524)
  projects id, pn and current role using the [NOWEB mapper](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/core/engines/noweb/groups.noweb.ts#L56-L69).
  The exact selected group list derives from [group metadata](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/core/engines/noweb/session.noweb.core.ts#L2199-L2230).
  In store-disabled mode, the [provider internals fetch all participating
  group metadata](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/core/engines/noweb/store/NowebInMemoryStore.ts#L153-L157)
  but only the exact selected group's participants are returned to the adapter.
  Do not claim provider-internal overhead is limited to that group.
- The auth-only in-memory store [explicitly refuses LID-to-PN lookup](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/core/engines/noweb/store/NowebInMemoryStore.ts#L165-L177).
  A current group LID without provider-supplied matching PN (except actual
  verified own /me LID/PN) means absence of a target phone is unverified.
  No guessing LID, no persistent store/full sync, no broad contacts/LIDs
  listing. A verified exact current member is not invited.
- [POST sendText](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/api/chatting.controller.ts#L79-L88)
  [NOWEB returns sendMessage](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/core/engines/noweb/session.noweb.core.ts#L1141-L1161).
  This is ordinary direct text, not recipient-specific native invite.
  The fixed existing-link copy can be forwarded, is not single-use, does
  not bypass join approval, and cannot establish recipient delivery/membership.

The optional IWahaExistingLinkInvitation has no generic message or life-cycle
method and cannot be registered with general sender/reader/admin in the same
service collection. The selected slot is configured independently, not
provided by command input. The adapter rechecks pinned version, exact
Working identity, store-disabled/no-webhook configuration, verified current
admin/member inventory, exact contact and approved existing-link digest
before one explicit fixed private text POST. It requires an independent
caller-supplied durable authorization recheck immediately before the POST.
No provider-supplied raw link/contact or receipt escapes its typed result.
It distinguishes positive exact receipt acceptance (same phone JID, fromMe,
opaque ID digest) from proven before-submit refusal or unknown outcome.
A potentially accepted request is never retried by the adapter. This does
not claim provider delivery. A return receipt addressed to unresolved LID
is unknown rather than a second attempt.

This source candidate is not integrated with the normal Intelliman sender
guard, which deliberately permits only group messages and owns the vendor key.
A dedicated owning invitation runtime/private typed operation and real
independent consent source are required before enabling an Intelliman worker.
No actual account, contact, provider calls, group membership change, package
publication, or deployment. This is separate from pending package PR #23
and the retained-history feature branch.

Private SDK 10.0.405 Release build 0 warnings/errors. The exact WAHA test
sources were compiled in an isolated MSTest.Sdk 4.5.3 proof project because
the wider repository test project requires unavailable offline Blazor / older
MSTest packages. All 14 tests passed (4 new provider invitation tests, 3
existing receipt, 7 existing group admin); exact synthetic HTTP path/shape,
current group/admin/account/contact/code checks, callback refusal, wrong
receipt/lost result, and dedicated role isolation. No thresholds or
published packages changed.
