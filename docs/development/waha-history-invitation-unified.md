# Unified opt-in retained history and existing-link invitation candidate

> Historical source review. For current registrations and authority boundaries, see [social adapters](../social-adapters.md). Release and live acceptance require separate evidence.

This is a source-only follow-on draft, not a merge or NuGet release of the
pending four-adapter candidate. Its exact base is
[91c778f](https://github.com/niobium-nz/Niobium/commit/91c778f1e0bcf6a176ed6393b822bcc1b9cdd2b4),
with independently reviewed candidate changes from
[887b37b](https://github.com/niobium-nz/Niobium/commit/887b37b060b7c4c0bacb62d4d8dfbf15c3ab4c60)
(retained history) and
[8013d3d](https://github.com/niobium-nz/Niobium/commit/8013d3db6574e97dec962ee30269025b81e15b8c)
(existing-link invitation). Both candidates have the same exact parent.
The nonoverlapping adapter APIs, implementations, original tests and documents
are retained byte-for-byte from their respective source commits. Their only
overlap, DependencyModule, combines the separate registrations without widening
the receipt, ordinary reader/sender or group-admin interface.

The invitation runtime must remain exclusive, including against both optional
retained-history interfaces. The registration guard rejects those combinations
in either order before adding a client. Similarly, group administration cannot
share either retained-history capability. The existing allowed opt-in pairs
remain the owning reader with retained inbound history, and the owning receipt
sender with retained exact outbound history. Neither history interface exposes a
send, admission, account lifecycle or group-administration action. Ordinary
sender/reader/receipt/admin capabilities remain independent of optional
invitation registration. The accepted send receipt uses the history candidate's
same exact schema-tagged NOWEB-v1 digest, with no identity framing change.

See the exact retained-history and invitation source handoffs for the actual
pinned provider surfaces and limitations. A retained page is not complete
history; an absent retained message is not negative delivery proof. The
existing-link invitation remains a dedicated fixed-link, one-submit capability
whose positive receipt never attests to handset delivery, group membership or
link use. It requires an independently verified current owner/contact/group/link
and the caller's durable authorization recheck. No corresponding provider,
contact, account, history or invitation request has actually been made here.

## Offline evidence

Pinned .NET SDK 10.0.405; private MSTest.Sdk 4.5.3 proof project compiled the
exact repository WAHA test files together with the actual WAHA/Helper/
Abstractions project sources. The wider non-WAHA solution and official workflow
are not claimed. Audited normal and locked restores passed; Release build
without package generation completed with 0 warnings and 0 errors.

| Exact fixture | Passed |
| --- | ---: |
| WahaClientTests (ordinary loopback HTTP regression) | 25 |
| WahaReceiptTests | 3 |
| WahaGroupAdminTests | 7 |
| WahaRetainedHistoryTests | 4 |
| WahaExistingLinkInvitationTests | 4 |
| WahaUnifiedCapabilityTests (cross-registration/order/isolation) | 12 |
| Combined | 55 |

No failures or skips; fake HTTP transports or loopback-only fixtures, no real
provider. The checked-in test project's earlier dependencies and release pins
are unchanged; local proof paths/locks/binaries are not part of this draft.

The repository's actual unchanged Detect-ChangedNuGetProjects.ps1 selects
only **Niobium.WhatsApp.Waha** for publication relative to 91c778, and the WAHA
project plus its nonpackable Niobium.Platform.Tests project for versioning.
This was run locally with checksum-verified PowerShell 7.6.6, not a workflow
dispatch or publishing command. It does not allocate a released version or
authorize publication, nor alter the previous four-adapter candidate/release.
Follow the later exact application source integration and normal release
verification; separate supervisor/private capability boundaries still apply.
