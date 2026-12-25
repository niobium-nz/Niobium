# Final signed framework release and consumer handoff — December 2026

All framework source was merged in the owner-approved review sequence. The exact
current-head hosted checks, independent formal reviews and main publication
runs passed. New package IDs are only Niobium.SNS and
Niobium.Platform.Notification.Email.SendGrid.

| Release | Verified main commit | Main hosted run | Verified artifacts |
|---|---|---|---|
| 5.0.136 (messaging) | [ba9a4bde](https://github.com/niobium-nz/Niobium/commit/ba9a4bde749ad4d12c693c21c03649671b778113) | [51793929371](https://github.com/niobium-nz/Niobium/actions/runs/51793929371) | 6 |
| 5.0.139 (registration + complete current graph) | [4ef05708](https://github.com/niobium-nz/Niobium/commit/4ef057081d193c517f72366eaa18cc9fcaa4ae59) | [51795402966](https://github.com/niobium-nz/Niobium/actions/runs/51795402966) | 41 |
| 5.0.142 (identity capability and errors) | [59ca7757](https://github.com/niobium-nz/Niobium/commit/59ca77572d04ce58fc0ed1384420fce05dbbc494) | [51798242377](https://github.com/niobium-nz/Niobium/actions/runs/51798242377) | 18 |
| 5.0.144 (SNS and SendGrid adapters) | [ea68f631](https://github.com/niobium-nz/Niobium/commit/ea68f6313e81b2b46ac2367ba7cff60f52bbffb1) | [51799332170](https://github.com/niobium-nz/Niobium/actions/runs/51799332170) | 7 |

Each exact artifact was fetched from the official public NuGet flat-container
feed, its package ID, version and repository commit verified from the nuspec,
and its NuGet.org repository signature validated with `dotnet nuget verify --all`.
Final combined source build completed with zero warnings/errors; 340/340
platform tests and 27/27 workflow-script assertions passed. Package floor
resolution now uses actually published latest same-line stable versions for
unchanged dependencies, not fictional or stale baseline versions.

## Final published framework package matrix

This table shows the newest version of each of the 43 framework packages
in the verified graph and its actual published Niobium minimum dependencies.
External dependencies remain in the corresponding package nuspec. Use existing
direct package references and inspect transitive resolution; do not introduce
redundant direct references simply to reproduce every row.

| Package ID | Signed version | Actual Niobium dependencies/minimums |
|---|---|---|
| `Niobium.Abstractions` | `5.0.139` | — |
| `Niobium.Channel` | `5.0.139` | `Niobium.Abstractions 5.0.139`, `Niobium.Helper 5.0.139` |
| `Niobium.Channel.Blazor` | `5.0.142` | `Niobium.Abstractions 5.0.139`, `Niobium.Channel.Identity 5.0.142`, `Niobium.Channel 5.0.139`, `Niobium.Helper 5.0.139` |
| `Niobium.Channel.Blazor.Fluent` | `5.0.142` | `Niobium.Channel.Blazor 5.0.142` |
| `Niobium.Channel.Identity` | `5.0.142` | `Niobium.Channel 5.0.139`, `Niobium.Identity 5.0.142` |
| `Niobium.Channel.Identity.Blazor` | `5.0.142` | `Niobium.Channel.Blazor 5.0.142`, `Niobium.Identity 5.0.142` |
| `Niobium.Channel.Profile` | `5.0.142` | `Niobium.Channel 5.0.139`, `Niobium.Identity 5.0.142`, `Niobium.Profile 5.0.142` |
| `Niobium.Channel.Speech` | `5.0.142` | `Niobium.Channel.Identity 5.0.142`, `Niobium.Channel 5.0.139`, `Niobium.Messaging 5.0.139` |
| `Niobium.Channel.Speech.Blazor` | `5.0.142` | `Niobium.Channel.Speech 5.0.142` |
| `Niobium.Database.StorageTable` | `5.0.142` | `Niobium.Helper 5.0.139`, `Niobium.Identity 5.0.142` |
| `Niobium.Device` | `5.0.139` | `Niobium.Platform 5.0.139` |
| `Niobium.Device.IoTHub` | `5.0.139` | `Niobium.Device 5.0.139`, `Niobium.Platform 5.0.139` |
| `Niobium.Facebook.ScrapeCreators` | `5.0.139` | `Niobium.Helper 5.0.139` |
| `Niobium.File` | `5.0.139` | `Niobium.Abstractions 5.0.139` |
| `Niobium.File.Blob` | `5.0.142` | `Niobium.File 5.0.139`, `Niobium.Identity 5.0.142` |
| `Niobium.Finance` | `5.0.139` | `Niobium.Abstractions 5.0.139`, `Niobium.Helper 5.0.139` |
| `Niobium.Helper` | `5.0.139` | `Niobium.Abstractions 5.0.139` |
| `Niobium.Identity` | `5.0.142` | `Niobium.Abstractions 5.0.139` |
| `Niobium.Messaging` | `5.0.139` | `Niobium.Abstractions 5.0.139`, `Niobium.Helper 5.0.139` |
| `Niobium.Messaging.Dapr` | `5.0.139` | `Niobium.Helper 5.0.139`, `Niobium.Messaging 5.0.139` |
| `Niobium.Messaging.ServiceBus` | `5.0.142` | `Niobium.Identity 5.0.142`, `Niobium.Messaging 5.0.139` |
| `Niobium.Platform` | `5.0.139` | `Niobium.Abstractions 5.0.139`, `Niobium.Helper 5.0.139` |
| `Niobium.Platform.Blob` | `5.0.142` | `Niobium.File.Blob 5.0.142`, `Niobium.Platform.Identity 5.0.142` |
| `Niobium.Platform.Captcha.ReCaptcha` | `5.0.139` | `Niobium.Platform 5.0.139` |
| `Niobium.Platform.Finance` | `5.0.139` | `Niobium.Finance 5.0.139`, `Niobium.Platform 5.0.139` |
| `Niobium.Platform.Finance.Stripe` | `5.0.139` | `Niobium.Abstractions 5.0.139`, `Niobium.Helper 5.0.139`, `Niobium.Platform.Finance 5.0.139`, `Niobium.Platform 5.0.139` |
| `Niobium.Platform.Functions` | `5.0.139` | `Niobium.Platform 5.0.139` |
| `Niobium.Platform.Identity` | `5.0.142` | `Niobium.Identity 5.0.142`, `Niobium.Platform 5.0.139` |
| `Niobium.Platform.Notification` | `5.0.144` | `Niobium.Platform 5.0.139` |
| `Niobium.Platform.Notification.Apple` | `5.0.144` | `Niobium.Abstractions 5.0.139`, `Niobium.Helper 5.0.139`, `Niobium.Platform.Notification 5.0.144`, `Niobium.Platform 5.0.139` |
| `Niobium.Platform.Notification.Email` | `5.0.139` | `Niobium.Platform 5.0.139` |
| `Niobium.Platform.Notification.Email.Resend` | `5.0.139` | `Niobium.Platform.Notification.Email 5.0.139`, `Niobium.Platform 5.0.139` |
| `Niobium.Platform.Notification.Email.SendGrid` | `5.0.144` | `Niobium.Platform.Notification 5.0.144`, `Niobium.Platform 5.0.139` |
| `Niobium.Platform.Notification.Firebase` | `5.0.144` | `Niobium.Abstractions 5.0.139`, `Niobium.Helper 5.0.139`, `Niobium.Platform.Notification 5.0.144`, `Niobium.Platform 5.0.139` |
| `Niobium.Platform.OpenAI` | `5.0.139` | `Niobium.Platform 5.0.139` |
| `Niobium.Platform.Profile` | `5.0.142` | `Niobium.Identity 5.0.142`, `Niobium.Platform 5.0.139`, `Niobium.Profile 5.0.142` |
| `Niobium.Platform.ServiceBus` | `5.0.142` | `Niobium.Messaging.ServiceBus 5.0.142`, `Niobium.Platform.Identity 5.0.142` |
| `Niobium.Platform.Speech` | `5.0.142` | `Niobium.Identity 5.0.142`, `Niobium.Platform.Identity 5.0.142` |
| `Niobium.Platform.StorageTable` | `5.0.142` | `Niobium.Database.StorageTable 5.0.142`, `Niobium.Platform.Identity 5.0.142` |
| `Niobium.Profile` | `5.0.142` | `Niobium.Abstractions 5.0.139`, `Niobium.Helper 5.0.139`, `Niobium.Identity 5.0.142` |
| `Niobium.SNS` | `5.0.144` | — |
| `Niobium.SNS.Facebook` | `5.0.144` | `Niobium.Helper 5.0.139`, `Niobium.SNS 5.0.144` |
| `Niobium.WhatsApp.Waha` | `5.0.144` | `Niobium.Helper 5.0.139`, `Niobium.SNS 5.0.144` |

## Active application handoffs

- **Invoicing and Portal:** [invoicing migration details](invoicing.md);
  [Invoicing #157](https://github.com/niobium-nz/Niobium.Invoicing/issues/157),
  [Portal #4](https://github.com/niobium-nz/Niobium.Invoicing.Portal/issues/4).
  Use Channel.Identity/Identity/Platform.Identity 5.0.142,
  `LoginResult.Error` and definitive normalized Unauthorized outcomes.
  Typed email challenge and PIN assertion clients can take immutable
  `IdentityAssertionOptions(app, identityOrigin, "/auth")` per registered
  application without fabricated token exchange/resource endpoints. Explicit
  credential-safe transport remains mandatory. Preserve external MCP OAuth
  `invalid_grant` semantics. The shared exchange option
  `UseRfc8693SubjectTokenErrors` remains false by default; actual staged
  consumer rollout is separately validated, never inferred from package availability.
- **Intelliman:** [consumer migration details](intelliman.md);
  [Intelliman #180](https://github.com/niobium-nz/intelliman/issues/180).
  Messaging/Dapr 5.0.139; ServiceBus/Platform.ServiceBus 5.0.142;
  SNS/Facebook/Waha 5.0.144. Move app orchestration to neutral capability
  contracts while keeping provider-native account/lifecycle/retained-history
  operations at the explicit host edge. Preserve exact native source-bound
  DLQ reread EvidenceId verification, provider media/author identities,
  route/dispatch custody and fail-closed capability discovery.
  No route activation or production behavior change is implied.

Both active engineers received the verified versions and exact source commit
and own integration tests and delivery. Do not mix framework adoption into
unrelated currently reviewed/deployed changes.

## Inactive consumer handoff

See [inventory](inactive-consumers.md) and [preflight](preflight-2026-12-26.md).
The earlier synthetic 624/624 compatibility check was only preflight; it did
not substitute for published package restore or consumer delivery.
[Identity #26](https://github.com/niobium-nz/Niobium.Identity/pull/26) now
uses verified signed package versions, with official feed full Release build
(0 warnings/errors) and 102/102 local tests including fresh loopback Azurite.
Remaining inactive consumers Notification, AI Agent Driver and Store are
being verified against the signed versions. Their native reviews, current-head
workflows and independent approval remain required. The owner's framework
native-review exception applies only to Niobium PRs #37–40, never to other
repositories by implication.

No production feature flags, live message/email, or application accounts
were changed by framework package publication.
