# Azure Table and Blob adapter client lifetimes

Independent host registration owns independent provider authority. Configured
workload identity SDK clients are reused per DI host only, keyed by endpoint,
effective identity selection, interactive policy and retry/network settings.
These are trusted host configuration, not request data; create a new host for a
deployment-level authority change rather than mutating provider configuration
continuously. SDK HTTP transport retains efficient connection reuse.

Delegated operations verify current permissions, obtain a fresh resource token,
and construct a fresh lightweight client. No process-global SAS/credential or
resource-name cache spans authorization contexts. Provider clients and tokens
are not logged. The framework does not expand access or change grant policy.

Synthetic tests cover independent actual DI hosts, stable same-host client reuse,
concurrent acquisitions, configuration differences and delegated permission/token
re-acquisition. They construct clients only and make no external Azure calls.
Actual hosted integration remains a separate acceptance step.
