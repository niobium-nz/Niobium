# Niobium.SNS.Facebook

Public Facebook Page feeds through either ScrapeCreators or LurkAPI. Both implement
`IFacebookPageReader` and return Niobium's own Page batch, publication, photo and
downloaded-image contracts. Provider JSON, API keys and opaque pagination cursors
are not public contracts. Select one provider explicitly at composition; this
library does not retry, fall back or send your key to an arbitrary URL.

```csharp
using Niobium.SNS.Facebook;

// Application composition. Load only the selected provider's key from the secret store.
services.AddFacebookPageReader(FacebookPageProvider.LurkApi, lurkApiKey);

// Application code receives IFacebookPageReader. Stop at your budget/cutoff.
await foreach (FacebookPostBatch batch in reader.ReadByIdAsync(verifiedPageId, cancellationToken))
{
    foreach (FacebookPublication post in batch.Posts)
    {
        // Persist (batch.PageId, post.Id) for across-poll delivery deduplication.
    }
}
```

**Onboarding:** `ReadAsync` looks up a single-segment canonical Page URL or checks a numeric ID
before reading the logged-out timeline. For LurkAPI this uses the profile `id`
(not its Ad Library `page_id`) and requires the profile be explicitly a Page.
For a Page with an alternate URL shape, supply its independently verified numeric ID. Profile metadata alone is not evidence that the timeline is public. Persist the verified ID and use `ReadByIdAsync` for regular reads. That method expects you verified
the Page before configuration, uses only the timeline endpoint, and filters for
the exact Page author. One timeline request per batch, including empty batches;
there is no extra lookup for each poll. This library does not cover personal
accounts, groups or nonpublic content.

**Feed contract:** The adapters supply only a outer post ID and its
publication timestamp. A missing timestamp increments `UnverifiedTimes`; it is
not inferred from media or a shared original. Photo order follows the provider;
link previews, video thumbnails and shared-original photos are not downloaded.
For a LurkAPI post that mixes photos and previews, an image with no independently
identified Facebook photo is omitted. Unsupported attachments are marked, and
image downloads allow only bounded
JPEG/PNG from validated Facebook CDN URLs with no API key. Actual photo resolution
and availability may differ by provider. Repeated posts can appear across pages;
deduplicate by Facebook Page ID and publication ID, never by permalink,
caption, media, cursor or provider label. Each enumeration starts with a fresh
cursor; provider cursors are not persisted, expose only `HasMore`, and a cycle
fails the read.

**Migrating:** `Niobium.Facebook.ScrapeCreators` remains unchanged for existing
consumers. To opt in, replace the package and imports with
`Niobium.SNS.Facebook`, choose `FacebookPageProvider.ScrapeCreators` for the
first rollout if retaining the existing provider, and retain the same configured
Page IDs and checks. ScrapeCreators keeps the same publication ID it has always
returned; LurkAPI supplies a numeric ID. Before changing providers on an active
route, compare a bounded sample of stored/read pairs, including any opaque IDs or
reels, so historical deliveries aren't re-keyed. ID agreement in a fixture is
not a claim of live equivalence.
Do not reset persisted deduplication on a backend switch.

Provider reference: [ScrapeCreators posts](https://docs.scrapecreators.com/v1/facebook/profile/posts/),
[LurkAPI posts](https://lurkapi.com/docs/facebook/profile-posts),
[LurkAPI profile](https://lurkapi.com/docs/facebook/profile).


## Neutral SNS adoption

For provider/platform-neutral application code, register AddFacebookSocialFeed and use the Niobium.SNS ISocialFeedReader contract. The existing backend selection and strict source/media checks remain the same.
