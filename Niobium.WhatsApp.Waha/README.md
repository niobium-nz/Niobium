# Niobium.WhatsApp.Waha

These .NET 10 clients target the local WAHA Core 2026.11.1 NOWEB `default` session. The reader and sender each use their own process, API key, authentication volume and runtime ownership guard. The adapter never reads or copies session files.

## Register the role owned by the host

```csharp
using Niobium.WhatsApp.Waha;

// Reader host
services.AddWahaReader(readerSecret, port: 3000);

// In the separate sender host
services.AddWahaSender(senderSecret, port: 3000);
```

Supply the raw API key from private runtime configuration. Keep WAHA beside its client in the same trusted network namespace. The HTTP client talks only to IPv4 loopback. Keep all WAHA ports private. Do not register a reader or mount its credentials when no reader is enabled.

## Session control

Inject `IWahaReader` or `IWahaSender`. Each exposes `IWahaSession` operations. Call `VerifyRuntimeAsync` before enabling a role. The host owns the lifetime of the runtime and must enforce exclusive ownership, including during restart and replacement.

- Use `GetStatusAsync` to distinguish a missing session, temporary unavailability, startup, QR required, working, stopped and failed states. A missing response alone cannot authorize replacement or pairing.
- Only a deliberately authorized first setup may call `CreateStoppedAsync`. This creates the default session with the NOWEB history store disabled. `StartAsync` and `StopAsync` request the corresponding [WAHA transition](https://waha.devlike.pro/docs/how-to/sessions/). Check status for the result. No method deletes an existing session or automatically starts one.
- `GetQrPngAsync` requires the scan state. Restrict QR access to the owning operator and use non-cacheable responses. Never log the image or keep a copy.

Start and stop send an explicit zero-length body and disable the 100-continue handshake. If the connection closes without a response, the transition may already have happened. Read status and reconcile before any further action. Do not repeat the transition on a missing response.

## Group traffic

Pass a bounded incoming event and the configured source group to `IWahaReader.ReadMessage`. It accepts incoming text and ordinary JPEG or PNG events for that group. Unrelated and unsupported events return null. Keep the same reader instance for `DownloadImageAsync`. The adapter reconstructs a local path from the checked message key and refuses other origins, file names or readers. Protect event transport separately. The host must verify image contents before storage. The client checks MIME type, signature and an 8 MiB limit.

After checking the allowed destination, session ownership and readiness, call `IWahaSender.SendTextAsync` or `SendImageAsync`. Images use inline base64 and the supplied caption. A send requires a provider key identifying the expected group, the sending account's action and a nonempty message ID. Recipient delivery still needs independent evidence.

The clients disable redirects, cookies, proxies, standard HTTP resilience handlers and factory request logging. Keep tracing, network diagnostics, vendor logs and application logs free of keys, URLs containing message identifiers, QR data, bodies and group details. A failed or cancelled operation can have an uncertain outcome. Reconcile a write before deciding whether any new action is authorized.

### Receipt identity and reconciliation boundary

Consumers that persist per-operation acceptance evidence can opt into
`AddWahaReceiptSender` and inject `IWahaReceiptSender` (the normal
`IWahaSender` remains available). Both receipt methods preserve the selected
NOWEB text/image requests and validate the returned raw message key just as
the original methods do: expected group, fromMe true, nonempty provider ID.
The receipt exposes only the SHA-256 of the schema-tagged group + opaque ID
tuple. It confirms provider acceptance, not delivery to a recipient, and does
not imply a lost response can be reconciled.

The 2026.11.1 NOWEB sender uses the same socket sendMessage result for text and
photos. History is deliberately **not** added here: the normal configuration
disables persistent history. NOWEB's in-memory list can expose only cached
messages, may be lost across restart, and loads the cached chat before applying
the filter and pagination. The individual lookup requires a persistent store.
The group message conversion derives participant identity from the message key;
its aggregate acknowledgement uses the highest participant acknowledgement,
not proof of all recipients. Existing callers should record history unavailable
and apply their bounded uncertainty policy; no history-store enablement, new
GET route, media download, retry, or claim of recipient delivery is implicit.

Source evidence for this limit: [pinned NOWEB sender/options and message list](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/core/engines/noweb/session.noweb.core.ts),
[pinned message DTOs](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/structures/chatting.dto.ts)
and [in-memory store](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/core/engines/noweb/store/NowebInMemoryStore.ts).
The text request DTO exposes an optional generated message ID, while the image
request DTO does not. The receipt interface deliberately sends neither: it
cannot claim idempotent submission or pre-assign a verified identity to both.

### Separate group-administration operator

Only a separately configured, independently verified owning admin runtime can
opt into `AddWahaGroupAdmin` / `IWahaGroupAdmin`. The interface cannot send
messages, pair, start, stop, or change unrelated group settings. It is not
registered alongside the Reader or Sender. The app must authorize the exact
group and participants, independently confirm the account's current administrator
role and group access, and reconcile after uncertainty; this library is not a
moderation policy or a grant of permissions.

For pinned WAHA Core NOWEB 2026.11.1, read participants with the normalized v2
contract and pending join requests through their list endpoint. Return opaque
participant IDs, optional provider-reported phone identifiers, roles and request
metadata; an unavailable timestamp (provider zero) stays unknown. Approve and
remove use only the exact supplied participant IDs, maximum 20 per call.
No add, reject, promote, bulk catch-all or automatic retry is exposed. Reads
fail closed on malformed/duplicate identities and exceedance of the bounded
response inventory (1024 records; underlying JSON body cap 256 KiB). Mutation
results are returned in input order; accepted requires an explicit matching
provider identity and positive result, 4xx per-participant refusal is denied,
missing/ambiguous/uncertain results are unknown. Whole-request 401/403 is an
explicit refusal, not a diagnosis of why permission was refused. Unknown results
must not be automatically repeated. The only identity equivalence is the
documented same-prefix raw phone-JID suffix conversion; opaque LID and optional
phone alias are never inferred to be equivalent; raw result identity is preserved.

Evidence: [official group API](https://waha.devlike.pro/docs/how-to/groups/),
[pinned controller](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/api/groups.controller.ts),
[pinned NOWEB implementation](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/core/engines/noweb/session.noweb.core.ts),
[pinned normalization](https://github.com/devlikeapro/waha/blob/985aa2de9cadd2eb9320418b669da98ed69fba30/src/core/engines/noweb/groups.noweb.ts)
and [pinned raw Baileys result shape](https://github.com/devlikeapro/Baileys/blob/1b2092437dac51c71a91ecfffa35973256e0bd72/src/Socket/groups.ts).
This is an offline typed contract, not proof of admin capability on any particular
account. The existing private relay supervisor must not be expanded to expose
these paths. Any controlled TEST approve/remove and actual per-participant
readback require separate authorization and verification, not fixture evidence.


## Neutral SNS adoption

For neutral application flows, register AddWahaSocialReader or AddWahaSocialSender in the corresponding isolated host and use the Niobium.SNS contracts. Native reader/session/admin/history/invitation operations remain explicit and separately authorized. The neutral sender only confirms provider acceptance.
