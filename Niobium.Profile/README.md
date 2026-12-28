# Niobium.Profile

Niobium.Profile provides core abstractions and base types for user profile data in the Niobium ecosystem. It defines contracts for profile entities, preferences, and extensibility points for business applications.

## What is this project about?
- Defines interfaces and base types for user profile data, preferences, and extensibility.
- Used as a foundational dependency by Niobium.Channel.Profile and other Niobium.* packages.
- Ensures a consistent contract for profile entities and related business logic.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:

```
dotnet add package Niobium.Profile
```

### 2. Use the Abstractions in Your Code
The existing `IProfile` interface requires these wire fields. Preserve their spelling for compatibility. For independent Table models, use business names and `EntityKey` attributes.

```csharp
using Niobium.Profile;

public class UserProfile : IProfile
{
    public Guid PartitionKey { get; set; }
    public Guid RowKey { get; set; }
    public DateTimeOffset? Timestamp { get; set; }
    public string? ETag { get; set; }
}
```

### 3. Integrate with Other Niobium Packages
Niobium.Profile is automatically referenced by Niobium.Channel.Profile and other Niobium.* packages. Just add the relevant Niobium.* packages to your project and use the shared contracts.

## Authoritative Profile operations

Use `IAuthoritativeProfileService<T>` for fresh, authority-bound reads and
conditional first creation. The dedicated container-owned transport disables redirects, cookies, ambient
credentials and application retry handlers for this capability; generic/client-
factory overrides cannot select its transport. Normal `IProfileService<T>` read/merge
remains available. A read returns Found with an exact application/subject-bound
profile, Missing for any received Profile GET HTTP 404, Conflict for HTTP 409,
or a distinct access/rejected/invalid-response/unavailable outcome. The owner-approved
[Identity #42 contract](https://github.com/niobium-nz/Niobium.Identity/issues/42#issuecomment-8143522130)
assumes the configured service and route are healthy: plain, previously marked,
and route-generated 404 have the same absence meaning, with no body, marker,
cache-header requirement or extra probe. A request that receives no HTTP response
is a dependency failure, not a 404. Both read and create retain no-cache/no-store
requests. Successful representations still require no-store and no positive Age;
404 and 409 are classified by status rather than freshness or response content.
A finite deadline
(ProfileOptions.AuthoritativeTimeout, at most thirty seconds) covers
credential acquisition, request headers and bounded response reads. Creation sends the authority-defined
registration payload with If-None-Match: * and recognizes only the explicit Created receipt or observed precondition
conflict. Existing registration calls keep their Web/camelCase default. For an
existing authority-defined schema whose stored business fields use declared DTO
member names, explicitly select `ProfileRegistrationFieldNames.DeclaredMemberNames`
with the overload `CreateIfAbsentAsync(tenant, user, registration, fieldNames, cancellationToken)`.
Explicit `JsonPropertyName` attributes continue to apply. This limited choice is a
product schema compatibility decision, not arbitrary serializer or transport configuration.
Legacy custom implementations that do not implement this overload reject a non-default choice
without substituting camelCase. The shared client validates that top-level logical
field names are unique (ordinal-ignore-case), including unknown fields and route
metadata. Ambiguous successful JSON remains invalid, even if values are identical.
An HTTP 409 is Conflict, never a missing Profile, irrespective of legacy markers.
Ordinary nullable `RetrieveAsync` returns null for an actually received GET 404;
other HTTP errors or lost responses retain their existing failure behavior. Its
successful Web deserialization keeps the configured content limit for declared
content length and the actual decoded UTF-8 stream, including buffered and
unknown-length responses, alongside whole-read timeout and duplicate-field
validation. The existing nullable API is not proof
of authoritative absence for a business decision. Merge validates unique logical
fields in its existing serialized payload before sending. Merge surfaces explicit HTTP error-class status instead of treating it as
success; unexpected non-error-class responses become a sanitized BadGateway.
The durable Profile authority owns preservation of existing row spelling and ETag
concurrency. No method silently migrates historical fields or endorses retry of an uncertain write. A conflict is not proof of which caller created the profile; read back
exact identity and registration details. An uncertain mutation, including a lost response
or post-submission cancellation, must be reconciled using the authoritative read,
never an unconditional overwrite. Validate and authorize the product-specific
registration in the owning domain; a received 404 alone grants no access and
does not automatically initiate a write. This capability does not enroll users
or assign entitlements. The client package upgrade must precede removal of legacy
server markers, with downstream client compatibility verified separately.

The base registration creates the dedicated transport only on resolution.
Choose the Channel or Platform adapter to register typed services. In Blazor WebAssembly the explicit authoritative capability uses a
dedicated browser Fetch handler and requires the host to supply supported browser
request-option and streaming setters. For example, a Blazor app with the
existing `Microsoft.AspNetCore.Components.WebAssembly.Http` extensions can set:

```csharp
using Microsoft.AspNetCore.Components.WebAssembly.Http;

// The Niobium.Channel.Profile adapter also registers the typed client services.
Niobium.Channel.Profile.DependencyModule.AddProfile(services, options =>
{
    options.ProfileServiceHost = trustedProfileOrigin;
    options.SetBrowserAuthoritativeRequestOption =
        (request, name, value) => request.SetBrowserRequestOption(name, value);
    options.SetBrowserAuthoritativeResponseStreaming =
        (request, enabled) => request.SetBrowserResponseStreamingEnabled(enabled);
});
```

The shared capability supplies the fixed Fetch security options
redirect=error, cache=no-store, credentials=omit and response streaming enabled.
If either browser interop setter is absent, authoritative calls return
Unavailable before authenticating or sending a request. They never fall back to
the legacy browser client; ordinary read/merge remain available. Validate the
actual browser transport and CORS response header exposure against a synthetic
TEST Profile authority before adopting browser authoritative operations.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
