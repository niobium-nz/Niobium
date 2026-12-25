namespace Niobium.Platform.Notification.Email.SendGrid
{
    public sealed class SendGridEmailOptions
    {
        public string ApiKey { get; set; } = String.Empty;

        internal static void ValidateKey(string key)
        {
            if (String.IsNullOrWhiteSpace(key) || key.Any(c => c is < '!' or > '~'))
                throw new InvalidOperationException("A valid SendGrid credential must be supplied by the host.");
        }
    }
}
