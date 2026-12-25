namespace Niobium.Platform.Notification.Email.SendGrid
{
    /// <summary>Adapter-specific template mapping. Application consumers use INotificationChannel.</summary>
    public abstract class SendGridEmailNotificationChannel(Lazy<INofiticationChannelRepository> openIDManager,
        SendGridEmailTransport transport) : EmailNotificationChannel(openIDManager)
    {
        protected override async Task<OperationResult> SendEmailAsync(
            string brand, string email, NotificationContext context, int templateID,
            IReadOnlyDictionary<string, object> parameters)
        {
            SendGridEmailRequest request = await MakeRequestAsync(brand, email, context, templateID, parameters);
            return await transport.SendAsync(request);
        }

        protected abstract Task<SendGridEmailRequest> MakeRequestAsync(
            string brand, string email, NotificationContext context, int templateID,
            IReadOnlyDictionary<string, object> parameters);
    }
}
