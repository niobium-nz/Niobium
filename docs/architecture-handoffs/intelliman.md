# Intelliman — messaging and SNS adoption handoff

Status: framework candidates only; do not switch running deployments or live routes.
Tracking: [Intelliman #180](https://github.com/niobium-nz/intelliman/issues/180).
Framework [#37](https://github.com/niobium-nz/Niobium/pull/37) candidate b4e0cf86463bf4bb4ce37d24b34d269fc9f5f159 (287/287 local tests, clean full Release build); [#39](https://github.com/niobium-nz/Niobium/pull/39) candidate 27bdd3610f5ab5c315ef604c71e6682bbf63da74 (283/283; verified hosted PR CI). Registration [#40](https://github.com/niobium-nz/Niobium/pull/40) is complementary. Required native/independent reviews and signed NuGet publication still pending. No published candidate version yet.

## Dapr and explicit messaging settlement

- Replace app-side IDaprQueuePublisher<T>, IDaprQueueHandler<T> imports with Niobium.Messaging IMessagePublisher<T>.PublishAsync(message,token) and IMessageHandler<T>.HandleAsync(message,token). Dapr-specific options/registration/endpoints belong to host composition. Update all four current handler bindings.
- Keep frozen route, queue and outbox operation identity semantics. Receipt/return success signals acceptance not delivery; never blindly retry an ambiguous send. Handler successful return is deliberate; failure/cancellation must not acknowledge.
- Remove reliance on legacy IMessagingBroker.DequeueAsync or disposal-as-ack; use optional IManualMessagingReceiver<T>.ReceiveAsync single/batch + explicit MessageDelivery<T>.AcknowledgeAsync only after required work. Dispose does not acknowledge. One uncertain ack attempt on a handle cannot be retried; reconcile/deduplicate redelivery.

## Read-only dead-letter evidence

IDeadLetterInspector.PeekAsync yields bounded page/opaque continuation. IDeadLetterEvidenceReader.ReadEvidenceAsync(evidenceReference) reads *exact* previously referenced source-bound row; evidence reference is distinct from cursor and not itself content/authority proof.
- Persist source scope, EvidenceReference and EvidenceId; compare expected body hash/length and MessageIdSha256 plus current ownership to durable record. Null means exact row no longer observable; never substitute next row. Preserve limit/omission/reason privacy; never leak raw bodies or identifiers.
- Existing persisted native Service Bus sequence requires explicit migration: the native inspector remains at provider host edge for exact legacy `ReadLegacyEvidenceAsync(long)`; only transition after observed source and hashes match. No cross-provider sequence reinterpretation or implicit mutation/repair/replay/delete.

## SNS capability graph

Add real released Niobium.SNS as capability reference when required; select actual channel/provider in composition. ISocialCapability advertises channel and supported features; unsupported features are not inferred from the channel. ISocialFeedReader with AddFacebookSocialFeed(provider,key) applies to both existing Page providers. AddWahaSocialReader / AddWahaSocialSender register role-local ISocialInboundReader and ISocialSender. Host actual ingress handles native bytes, then neutral SocialPublication flows. SocialMediaReference is transient and *instance-bound*; download with originating pinned source, preserve original supported media and fail closed on mismatch/unsupported.
- Keep existing native WAHA QR/link/runtime/admin/invite/retained-history operations and account fingerprint/Working proofs at explicit trusted host edges. ISocialInboundReader does not represent complete history. Neutral endpoint is not the account authority. Separate reader/sender role proof and credential volume.
- Preserve verified Page/author ID, provider pagination/time boundaries, publication IDs and grouping/deduplication. Neutral receipt ProviderIdentitySha256 is provider acceptance only; preserve scoped verification and ambiguous send reconciliation.
- Source-to-destination proof and exact retained-evidence comparison must pass in isolated TEST against actual signed graph; no live route activation, new account linking, real group send, or permission expansion implied by this handoff.

## Acceptance

Follow #180 and current release graph, update coherent direct references and graph security/lock checks, ensure test/default and optional adapter graphs remain separated. Re-run existing Dapr, DLQ point proof/recovery, sender receipt and Page/WAHA media/update tests using synthetic fixtures. Validate selected signed package versions transitively and exact stopped TEST image where authorized; deployment/route activation are separate. Keep old image/package rollback and current operator boundaries.
