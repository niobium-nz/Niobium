# Retained NOWEB history candidate (Intelliman #21 / #20)

> Historical source review. For current registrations and authority boundaries, see [social adapters](../social-adapters.md). Release and live acceptance require separate evidence.

Pin: WAHA Core NOWEB 2026.11.1 source
[985aa2de9cadd2eb9320418b669da98ed69fba30](https://github.com/devlikeapro/waha/tree/985aa2de9cadd2eb9320418b669da98ed69fba30).
The [GET chat messages controller](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/api/chats.controller.ts#L126-L145)
accepts exact chat, inclusive second filters, from-me, offset/limit and
downloadMedia=false. [NOWEB conversion](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/core/engines/noweb/session.noweb.core.ts#L1679-L1705)
uses the same processIncomingMessage/toWAMessage identity/body as live; rows
may be dropped by provider conversion. [The message ID framing](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/core/engines/noweb/utils.ts)
contains direction, group, raw engine ID and optional participant. The reader
candidate verifies exact group, direction and serialized ID against the raw
key, verifies UTC timestamp and independently checks the owning account
fingerprint before and after each bounded private GET. It accepts only
ordinary unwrapped conversation/extended text agreeing with normalized body.
Unsupported privacy-sensitive wrappers, status or unknown rows are not
recovered.

The [memory store](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/core/engines/noweb/store/NowebInMemoryStore.ts)
does support listing retained data, but internally loads the full group list
before filtering, sorting and pagination. Its in-memory event store can clear
messages on latest history sync, ignores ON_DEMAND history and is not durable.
No individual-message lookup in this mode. Neither a short nor empty response
is a verified end or proof of absent data, and fixed-window offsets may shift.
These adapters bound client request count, offset, returned entries, elapsed
time and response bytes; they cannot bound the provider implementation's
internal full-list work. No new persistent/full-sync store or history fetch,
read acknowledgement, account lifecycle, or provider action is introduced.

[MediaManager](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/core/media/MediaManager.ts)
returns metadata before fetch/save when download=false. History conversion may
also process quoted media with the same options. Always use false. Image or
other media remains unresolved unless already durably observed; never forward
only its caption or infer previously unavailable bytes. Existing live reader
image behavior is unchanged.

Explicit opt-in interfaces: IWahaRetainedReaderHistory for inbound ordinary
text, IWahaRetainedTargetHistory for a known outbound identity digest only.
Both are read-only capabilities, separate registrations and role-specific
credentials; no default activation or exposure through IWahaReader/IWahaSender.
The outbound proof uses exactly the same schema-tagged NOWEB-v1 digest of
physical group and raw provider ID as the existing accepted send receipt.
It proves a single retained exact identity in the bounded interval only when
the caller already has that verified digest and independently owns the frozen
group binding/claim. It never matches body/time alone, infers absence of send,
or supplies an identity for an unknown submission. Intelliman's existing
sender supervisor refuses history GET; a separately reviewed, explicitly
scoped account-proof/allowed-group GET capability would be required before use.
Do not widen the existing normal sender guard or activate this draft.

All current evidence is offline synthetic. The existing source-identity and
account binding must be verified in a controlled TEST before explicit recovery,
and #20 requires already-known provider identity and exact frozen target.
No public package publication or live account access.
