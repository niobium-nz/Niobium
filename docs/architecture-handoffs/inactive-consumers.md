# Consumer survey and adoption plan — inactive repositories

Candidate framework changes #37–40 (all initial hosted PR checks green, successor checks/review and actual package publication pending). The separate host/credential client lifetime scope is #41. Survey checked default-branch source, project refs and target frameworks; it is not proof of private or externally maintained consumption. Package upgrade decisions use real signed release and each repository's delivery process.

| Repository/checkpoint | Baseline relevant references | Next step |
|---|---|---|
| Niobium.Identity 43f40fa | .NET 10, Platform.Identity/StorageTable/Functions 5.0.0 | Upgrade coherent supported graph, confirm shared middleware/RFC exchange behavior, synthetic Azurite integration in TEST and isolation. Keep legacy RFC8693 mode unless explicit post-client verification. |
| Niobium.Notification 1bb2ab8 | .NET 10, Abstractions/Messaging/File 4.2.66; Email/Functions/StorageTable/Blob/ServiceBus/Resend/ReCaptcha 4.2.70 | Evaluate 5.0 release alignment; existing Resend adapter does not need new SendGrid package. Verify delivery, notification templates, provider outcome/cancellation, explicit ack and storage. |
| Niobium.Store 1e705e5 | mixed net8/net10; Messaging/Abstractions 4.0.60/61; platform integrations 3.4.29–4.0.61 | Determine exact project compatibility, never force net10 packages onto net8 projects; if a runtime migration is required document separately. Verify finance/storage/notification boundaries. |
| Niobium.AI.Agent.Driver dffb0b2 | .NET 10, Abstractions 4.2.66, Platform.StorageTable/Functions 4.2.70 | Align compatible published references; verify host configuration, data and auth integration against synthetic inputs. |

No inactive direct use of removed OAuthError, verified-email IdentityService methods, legacy Dapr interfaces, dequeue/dispose-as-ack, IdentityServiceOptions.Instance or SendGrid-specific types was found in surveyed source. Existing direct higher-level dependencies still need graph-wide compatibility proof. No added direct lower-level package merely to coerce an upgrade. Niobium.IoT, Niobium.AI, Niobium.AI.Ecommerce, Niobium.DevOps and ecom-ptrb-vol had no relevant direct package references in inspected projects. Current Banzhuanman master 0efa004b and pinned C# reference use independent transports/dependencies; Rust maintainer confirmed no framework dependency affected.

## Post-release work
1. Confirm actual per-package signed versions, source commit/main workflow and changed-project propagation; update applicable consumers in feature branches. Don't replace package references with candidate ProjectReferences as evidence.
2. Restore from intended feed, audit exact resolved direct/transitive versions and compatibility (including older baseline requirements); keep warnings visible. Run repository-specific build/test/CI, native and independent approvals, and document any incompatibility. No automatic deployment or forced runtime migration.
3. Coordinate active Invoicing and Intelliman separately via their handoffs. For inactive repositories, responsible framework maintainer carries eligible changes through reviewed merge and records exact completion or justified blockers. Unrelated main/PROD configuration and data not changed.
