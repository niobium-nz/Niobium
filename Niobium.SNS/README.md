# Niobium.SNS

Shared, infrastructure-neutral social network capabilities. Application flows
depend on these contracts, while host composition selects a channel, provider,
authorized runtime and account/destination binding.

| Capability | Facebook Page (ScrapeCreators/LurkAPI) | WhatsApp (WAHA) |
| --- | --- | --- |
| Public feed discovery/polling | yes | no |
| Native inbound-event decode at host ingress | no | yes |
| Download supported original image media | yes, from originating feed instance | yes, from originating reader instance |
| Text/image send, provider receipt | no | yes, separately configured sender role |

Inspect registered `ISocialCapability` instances for the channel and supported
features; selecting a channel alone does not guarantee support. Keep provider
JSON, keys, QR/session lifecycle, admin, invitation, retained-history and other
privileged or provider-specific operations at explicit host/native boundaries.
These operations are **not** automatically exposed by a neutral reader or sender.
Media handles are temporary and instance-bound. Deduplicate by verified source
and publication ID, not provider cursor or image URL. A send receipt is provider
acceptance only. Ambiguous sends must be reconciled instead of blindly retried.

## Composition and flow

The host calls `AddFacebookSocialFeed(provider, key)` for a public feed or
`AddWahaSocialReader(key)` / `AddWahaSocialSender(key)` for the corresponding
role-local WAHA operation. Existing provider APIs remain available during rollout.
A flow can depend on only the shared contract:

```csharp
public sealed class ForwardMedia(ISocialSender sender)
{
    public Task<SocialSendReceipt> SendAsync(SocialEndpoint destination,
        SocialMediaContent image, string caption, CancellationToken token)
        => sender.SendImageAsync(destination, image, caption, token);
}
```

The caller selects the instance already bound to an authorized account. Separate
role/process/auth-volume and producer checks still apply. Do not use an endpoint
as proof that a selected account may publish to that group. A host needing
multiple accounts must choose explicit registered instances; these interfaces do
not automatically discover or link accounts.
