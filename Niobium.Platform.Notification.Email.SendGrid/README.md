# Niobium.Platform.Notification.Email.SendGrid

Provider-specific email template request, attachment mapping and SendGrid HTTP
transport. Consumer flows use Niobium's existing INotificationChannel or
INotificationService; only the adapter/composition root references this package.

## Migration

Previous versions of Niobium.Platform.Notification exposed SendGridEmail*
types directly. They move to this separate package and namespace
Niobium.Platform.Notification.Email.SendGrid. Update any concrete SendGrid
channel extensions and references together before upgrading. The generic
notification assembly no longer references SendGrid. Public package/assembly
migration is intentional; existing binary extensions must be rebuilt.

Register the transport for each host with AddSendGridEmailTransport, obtaining
its key from the host's private secret configuration. Remove old static
Initialize(key) calls. Pass the injected SendGridEmailTransport to the
SendGridEmailNotificationChannel base constructor. Keep MakeRequestAsync
provider-type implementation in an adapter-specific subclass; the neutral
EmailNotificationChannel owns recipient resolution and validation. The existing
simple IEmailNotificationClient remains separate: it cannot describe templated
personalizations and inline attachments without dropping semantics.

The transport keeps the existing snake_case request representation, uses
per-request credentials at a fixed HTTPS endpoint, disables redirects and
automatic retries for this side-effecting operation, and reports 2xx acceptance
only. It does not expose a raw upstream error body or promise recipient delivery.
