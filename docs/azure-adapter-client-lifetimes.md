# Azure adapter client ownership

Capability adapters own provider clients and credentials. Independent service
providers must not share mutable provider clients or authorization state.

- Configured workload identity: Table, Blob and Service Bus reuse stable SDK
  clients only within their DI host. Cache keys use the effective provider
  endpoint, identity selection, interactive policy and transport/retry options.
  An application can select distinct configured broker options without changing
  another broker. These options are trusted host configuration, not request
  data. Configure a new host for a deployment-level authority change; do not
  continuously mutate runtime provider configuration. No process-global cache of
  SAS, client credentials, names or SDK connections.
- Delegated authorization: every operation checks current authenticator
  permissions and retrieves the current token for the selected provider resource.
  Table and Blob clients are fresh; Azure SDK HTTP transport remains shared
  beneath those lightweight clients. Service Bus delegated clients and links are
  owned by the operation, never by the configured-host cache. Send and peek close
  owned links/client on completion. A receive transfers the owned acquisition to
  its delivery handles; acknowledge or dispose each, including in failure paths.
  Batched delivery handles share acquisition until the last is closed. Do not
  keep handles alive after their intended processing or request scope. Cleanup
  without explicit acknowledgement never settles a message. Reconcile a failed
  acknowledgement rather than automatically repeat it.
- Host shutdown closes its configured Service Bus clients. Normal DI ownership
  and concurrent operation rules apply. Host must stop active processing before
  disposing the service provider. Native dead-letter inspection remains an
  explicit separate host-owned provider client; no mutation or identity
  expansion implied by this ownership model.

Regression tests construct synthetic SDK clients without requesting Azure
credentials or making a network request. They cover independent client graphs,
concurrent reuse, configuration key distinction, delegated permission/token
reacquisition, and delivery cleanup/acknowledgement. Actual TEST hosted service
integration remains a separate acceptance step; no production grant changes.
