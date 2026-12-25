namespace Niobium.Platform.Notification.Email
{
    /// <summary>Shared email channel recipient selection and validation. Concrete adapters own
    /// template mapping, submission and translation of provider responses.</summary>
    public abstract class EmailNotificationChannel(Lazy<INofiticationChannelRepository> openIDManager) : INotificationChannel
    {
        public async Task<OperationResult> SendAsync(
            string brand,
            Guid user,
            NotificationContext context,
            int templateID,
            IReadOnlyDictionary<string, object> parameters, int level = 0)
        {
            if (level != (int)OpenIDKind.Email)
            {
                return OperationResult.NotAllowed;
            }

            string? email = null;
            if (parameters.ContainsKey(NotificationParameters.PreferredEmail)
                && parameters[NotificationParameters.PreferredEmail] is string s)
            {
                email = s;
            }

            if (email == null)
            {
                if (user == Guid.Empty)
                {
                    return OperationResult.NotAllowed;
                }

                List<OpenID> channels = await openIDManager.Value.GetChannelsAsync(user, (int)OpenIDKind.Email).ToListAsync();
                if (channels.Count == 0)
                {
                    return OperationResult.NotAllowed;
                }

                // Preserve existing channel ordering; recipient-selection policy belongs to the host/domain.
                email = channels.First().Identity;
            }

            return string.IsNullOrWhiteSpace(email)
                ? OperationResult.NotAllowed
                : !RegexUtilities.IsValidEmail(email)
                ? OperationResult.BadRequest
                : await SendEmailAsync(brand, email, context, templateID, parameters);
        }

        protected abstract Task<OperationResult> SendEmailAsync(
            string brand, string email, NotificationContext context, int templateID,
            IReadOnlyDictionary<string, object> parameters);
    }
}
