# Niobium developer documentation

Choose a task below or browse the [package catalog](package-catalog.md) and
[project references](development/project-inventory.md). New consumers should
start with [host composition](architecture-and-conventions.md),
[endpoint authorization](security-and-tokens.md), [resource grants](resource-access.md)
and [message delivery](messaging.md).

## Which source governs a change?

- **Contributors** follow [AGENTS.md](../AGENTS.md), [agent guidance](development/agent-guidance.md)
  and the [PR approval and release process](pr-approval-handoff.md). Run
  `python3 scripts/doc_context.py --task 'short non-sensitive task'` from the repository
  root with the task or affected paths before planning, resuming, editing and handing off.
- **Framework contracts** live in the task guides and owning packages. Check the
  linked tests and implementation against the [actual package graph](package-upgrades.md).
  A merged API, a published package and a consumer deployment are separate facts.
- **Policy** stays with its owner. [Identity](https://github.com/niobium-nz/Niobium.Identity/tree/main/docs/authentication)
  defines the upstream assertion. This framework owns [shared application exchange](rfc8693-exchange.md).
  [Invoicing](https://github.com/niobium-nz/Niobium.Invoicing/blob/main/docs/authentication-and-mcp-oauth.md)
  owns its OAuth grants and business authorization. [DevOps](https://github.com/niobium-nz/Niobium.DevOps/tree/main/docs)
  owns [Azure resource naming](https://github.com/niobium-nz/Niobium.DevOps/blob/f437f5a77dbec45296c0586b5bbe828d36eeb38b/docs/azure-resource-naming.md).
- **Evidence** includes [consumer examples](consumer-patterns.md), the
  [December authentication review](authentication-redesign-review.md) and
  [WAHA investigations](social-adapters.md#historical-provider-investigations).
  Treat dates, candidate status and package versions there as historical. Verify
  downstream acceptance for [#43](https://github.com/niobium-nz/Niobium/issues/43)
  and [#50](https://github.com/niobium-nz/Niobium/issues/50) separately.

## Reading paths

<!-- tasks -->
| Task | Rule | First check |
| --- | --- | --- |
| [Compose a host and register middleware](architecture-and-conventions.md#rule-architecture) | `architecture` | [IndependentRegistrationTests.cs](../tests/Niobium.Platform.Tests/IndependentRegistrationTests.cs) |
| [Design a shared capability or provider adapter](capability-contracts.md#rule-capabilities) | `capabilities` | [MessagingCapabilityTests.cs](../tests/Niobium.Platform.Tests/MessagingCapabilityTests.cs) |
| [Configure container probes and telemetry](container-hosting.md#rule-containers) | `containers` | [ContainerServiceDefaultsTests.cs](../tests/Niobium.Platform.Tests/ContainerServiceDefaultsTests.cs) |
| [Change keys or serialized contracts](model-contracts.md#rule-models) | `models` | [EntityMappingHelper.cs](../Niobium.Abstractions/EntityMappingHelper.cs) |
| [Change domain behavior or Table writes](domain-data-access.md#rule-domains) | `domains` | [GenericDomain.cs](../Niobium.Abstractions/GenericDomain.cs) |
| [Handle uncertain writes and HTTP failures](domain-data-access.md#rule-failures) | `failures` | [RepositoryFailureTests.cs](../tests/Niobium.Platform.Tests/RepositoryFailureTests.cs) |
| [Authenticate and authorize a protected operation](security-and-tokens.md#rule-security) | `security` | [TokenRoleTests.cs](../tests/Niobium.Platform.Tests/TokenRoleTests.cs) |
| [Exchange an Identity assertion for an application token](rfc8693-exchange.md#rule-exchange) | `exchange` | [ApplicationExchangeMiddlewareTests.cs](../tests/Niobium.Platform.Tests/ApplicationExchangeMiddlewareTests.cs) |
| [Implement verified email, PIN or browser login](rfc8693-exchange.md#rule-login) | `login` | [VerifiedEmailClientTests.cs](../tests/Niobium.Platform.Tests/VerifiedEmailClientTests.cs) |
| [Read or conditionally create a Profile](profile-and-role-provisioning.md#rule-profile) | `profile` | [AuthoritativeProfileTests.cs](../tests/Niobium.Platform.Tests/AuthoritativeProfileTests.cs) |
| [Provision or reconcile stored roles](profile-and-role-provisioning.md#rule-roles) | `roles` | [EntitlementProvisioningTests.cs](../tests/Niobium.Platform.Tests/EntitlementProvisioningTests.cs) |
| [Issue direct backend grants](resource-access.md#rule-grants) | `grants` | [SignatureService.cs](../Niobium.Platform.Identity/SignatureService.cs) |
| [Read, write or expose Blob files](files-and-blob-storage.md#rule-files) | `files` | [BoundedBlobDownloadTests.cs](../tests/Niobium.Platform.Tests/BoundedBlobDownloadTests.cs) |
| [Scope Azure storage clients to their authority](storage-client-lifetimes.md#rule-clients) | `clients` | [StorageClientLifetimeTests.cs](../tests/Niobium.Platform.Tests/StorageClientLifetimeTests.cs) |
| [Publish a message or route a receipt](messaging.md#rule-messaging) | `messaging` | [MessagingCapabilityTests.cs](../tests/Niobium.Platform.Tests/MessagingCapabilityTests.cs) |
| [Receive and acknowledge Service Bus deliveries](messaging.md#rule-settlement) | `settlement` | [MessagingCapabilityTests.cs](../tests/Niobium.Platform.Tests/MessagingCapabilityTests.cs) |
| [Inspect dead letters or verify evidence](messaging.md#rule-dead-letters) | `dead-letters` | [ServiceBusDeadLetterInspectorTests.cs](../tests/Niobium.Platform.Tests/ServiceBusDeadLetterInspectorTests.cs) |
| [Publish or handle a Dapr queue callback](messaging.md#rule-dapr) | `dapr` | [DaprQueueTests.cs](../tests/Niobium.Platform.Tests/DaprQueueTests.cs) |
| [Configure outbound HTTP and retries](http-clients.md#rule-http) | `http` | [HttpClientRedirectTests.cs](../tests/Niobium.Platform.Tests/HttpClientRedirectTests.cs) |
| [Poll public Facebook Pages and preserve source identity](social-adapters.md#rule-facebook) | `facebook` | [FacebookReaderTests.cs](../tests/Niobium.Platform.Tests/FacebookReaderTests.cs) |
| [Operate an isolated WhatsApp reader or sender](social-adapters.md#rule-waha) | `waha` | [WahaClientTests.cs](../tests/Niobium.Platform.Tests/WahaClientTests.cs) |
| [Check retained WhatsApp history](social-adapters.md#rule-history) | `history` | [WahaRetainedHistoryTests.cs](../tests/Niobium.Platform.Tests/WahaRetainedHistoryTests.cs) |
| [Review group membership or administration](social-adapters.md#rule-admin) | `admin` | [WahaGroupAdminTests.cs](../tests/Niobium.Platform.Tests/WahaGroupAdminTests.cs) |
| [Check an existing-link invitation](social-adapters.md#rule-invitations) | `invitations` | [WahaExistingLinkInvitationTests.cs](../tests/Niobium.Platform.Tests/WahaExistingLinkInvitationTests.cs) |
| [Build a Blazor or Fluent view](package-catalog.md#rule-channel) | `channel` | [DependencyModule.cs](../Niobium.Channel/DependencyModule.cs) |
| [Configure speech, IoT, CAPTCHA or OpenAI](package-catalog.md#rule-integrations) | `integrations` | [DependencyModule.cs](../Niobium.Channel.Speech.Blazor/DependencyModule.cs) |
| [Compose payments or handle a webhook](package-catalog.md#rule-payments) | `payments` | [DependencyModule.cs](../Niobium.Platform.Finance/DependencyModule.cs) |
| [Select a notification channel or email transport](package-catalog.md#rule-notifications) | `notifications` | [SendGridAdapterTests.cs](../tests/Niobium.Platform.Tests/SendGridAdapterTests.cs) |
| [Compare consumer implementations](consumer-patterns.md#rule-examples) | `examples` | [GenericDomain.cs](../Niobium.Abstractions/GenericDomain.cs) |
| [Review security and negative tests](security-review-checklist.md#rule-review) | `review` | [TokenRoleTests.cs](../tests/Niobium.Platform.Tests/TokenRoleTests.cs) |
| [Release NuGet packages or upgrade a consumer](package-upgrades.md#rule-packages) | `packages` | [WorkflowScripts.Tests.ps1](../.github/scripts/tests/WorkflowScripts.Tests.ps1) |
| [Verify PR approval, merge and release](pr-approval-handoff.md#rule-delivery) | `delivery` | [main.yaml](../.github/workflows/main.yaml) |
| [Update guidance and automatic reminders](development/agent-guidance.md#rule-documentation) | `documentation` | [test_documentation.py](../scripts/test_documentation.py) |
<!-- /tasks -->

## Evidence baseline

The original cross-repository review was performed on 2026-11-08 against the default `main` branches at these commits:

| Repository | Inspected commit |
| --- | --- |
| [Niobium](https://github.com/niobium-nz/Niobium/tree/0f385e8274c4bcbf2a186b745c928361af0215d9) | `0f385e8274c4bcbf2a186b745c928361af0215d9` |
| [Niobium.Store](https://github.com/niobium-nz/Niobium.Store/tree/db600f117002509c932d8d60321f9892f8cb7263) | `db600f117002509c932d8d60321f9892f8cb7263` |
| [Niobium.Notification](https://github.com/niobium-nz/Niobium.Notification/tree/adb9e59dd4428e1c8bf496fc40a42699bd003ba0) | `adb9e59dd4428e1c8bf496fc40a42699bd003ba0` |
| [Niobium.Invoicing](https://github.com/niobium-nz/Niobium.Invoicing/tree/1d7bd30b848fa0592656e7ca4a9671603252b918) | `1d7bd30b848fa0592656e7ca4a9671603252b918` |

Framework source links are relative to this checkout. Consumer implementation links are pinned to the inspected commits. When behavior changes, update both the explanation and its source references.

The [model-contract guide](model-contracts.md) adds a separately dated investigation
on 14 November 2026. It lists its own inventory baselines and pins its proposed
Notification API example to the companion implementation revision. That example
does not change the older baseline of the other guides or establish deployment.

### Source is not the resolved consumer package graph

The inspected Server project files declare the following direct integration versions:

- [Store Server](https://github.com/niobium-nz/Niobium.Store/blob/db600f117002509c932d8d60321f9892f8cb7263/src/Niobium.Store.Server/Niobium.Store.Server.csproj): Functions, StorageTable, ServiceBus, ReCaptcha and Stripe at `4.0.60`.
- [Notification Server](https://github.com/niobium-nz/Niobium.Notification/blob/adb9e59dd4428e1c8bf496fc40a42699bd003ba0/src/Niobium.Notification.Server/Niobium.Notification.Server.csproj): Functions, StorageTable, Blob, ServiceBus, Resend and ReCaptcha at `4.2.70`.
- [Invoicing Server](https://github.com/niobium-nz/Niobium.Invoicing/blob/1d7bd30b848fa0592656e7ca4a9671603252b918/src/Niobium.Invoicing.Server/Niobium.Invoicing.Server.csproj): Identity at `4.0.61`; Functions, StorageTable, ServiceBus and Profile at `4.0.60`.

These are declarations, not a fresh restore, a complete inventory of every project, a claim about the newest published versions, or proof of deployment. The older consumer references do not establish that every detail of current framework source is present in their binaries. Verify the resolved dependency graph and package-to-source correspondence before implementing or diagnosing behavior. The existing [package guide](package-upgrades.md) describes that process and its separately dated release evidence.

## How to interpret the guidance

**Implemented** describes a path visible in the inspected source. **Consumer pattern** describes an application decision, not a universal framework policy. **Recommendation** describes a development safeguard or proposed test; it does not mean the safeguard is already enforced.

The review traced host registration, HTTP entry checks, token parsing and exchange, resource grants, storage factories, file operations, messaging transport and representative domain/flow code. It did not run a penetration test, contact production services, validate live RBAC or secrets, restore all consumer packages, or execute their runtime test suites. The known-limitations guide records source-level findings and verification work rather than claiming deployed exploits or delivered fixes.

## Keeping the documentation useful

A behavior-changing PR should name the affected abstraction, the consumer flow that demonstrates it, compatibility and migration constraints, failure semantics, and the tests that support the change. Keep security decisions at their actual trust boundary. Do not promote a workaround into a framework guarantee merely because one consumer currently uses it.

Keep general guidance under `docs/`. Editing a packaged README selects its package and transitive dependents for the release workflow. The existing workflow builds pull requests but gates NuGet publication away from pull-request events; release selection and merge effects are described in [package upgrades](package-upgrades.md). Do not merge, publish or deploy as an incidental part of a documentation task.
