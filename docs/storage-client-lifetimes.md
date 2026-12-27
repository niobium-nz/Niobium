# Azure Table and Blob adapter client lifetimes

<a id="rule-clients"></a>

<!-- rule:clients -->
Reuse configured Table and Blob clients within their owning DI host. Re-evaluate delegated permissions and acquire a client per operation. A cached authenticator signature can remain valid after a server policy change. Test independent hosts, expiry and principal changes.
<!-- /rule -->

Independent host registration owns independent provider authority. Configured
workload identity SDK clients are reused per DI host only, keyed by endpoint,
effective identity selection, interactive policy and retry/network settings.
These are trusted host configuration, not request data; create a new host for a
deployment-level authority change rather than mutating provider configuration
continuously. SDK HTTP transport retains efficient connection reuse.

Delegated acquisitions re-evaluate permissions from the authenticator's
available claims, call resource-token retrieval, and construct a fresh
lightweight SDK client. The adapters do not retain delegated SAS-bearing
SDK clients in a process-global or configured-host cache. A valid cached
access JWT or unexpired resource signature may still be returned by the
authenticator; a fresh client does not guarantee a new issuer request or
current server-side revocation. The separate [authenticator state](security-and-tokens.md#client-side-token-state)
still needs principal isolation and logout/account-switch checks. Provider
clients and tokens are not logged. The framework does not expand access or
change grant policy.

Synthetic tests cover independent actual DI hosts, stable same-host client reuse,
concurrent acquisitions, configuration differences and delegated permission/token
re-acquisition. They construct clients only and make no external Azure calls.
Actual hosted integration remains a separate acceptance step.
