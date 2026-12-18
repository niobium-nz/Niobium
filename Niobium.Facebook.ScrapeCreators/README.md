# Niobium.Facebook.ScrapeCreators

Use `AddScrapeCreatorsFacebook` to register `IFacebookPageReader` for public, active Facebook Pages. Supply the ScrapeCreators service key from the application's secret provider. No Facebook user login or Page administrator credential is involved.

Enumerate `ReadAsync` with a canonical Page URL or numeric ID. Each enumeration checks the public Page identity and reads batches by the resolved ID. The reader filters out posts without a matching author and requires a publication time, post ID and public permalink. The caller must check the resolved Page against its own source mapping, stop at the configured boundary, bound total reads and store ordinary progress separately. Service cursors are temporary.

Keep complete photo collections in their original order. Call `DownloadAsync` for each photo before advancing. A missing, malformed, oversized or unsupported photo fails the read. A link or video attachment sets `UnsupportedMedia` so callers can report ambiguous posts without forwarding preview images as originals. Supported photos are JPEG and PNG up to 8 MiB each. The client checks media type and signature.

Requests disable redirects, cookies, automatic resilience retries and client logging. The service key is attached only to fixed API requests. The host must exclude provider and CDN requests from any custom HTTP tracing that could capture addresses or headers. Keep signed image locations, cursors and post content private. Use a cancellation deadline for each poll.
