using System.Text.RegularExpressions;

namespace Niobium.WhatsApp.Waha
{
    public sealed partial class WahaMessage
    {
        public string Group { get; }
        public string MessageId { get; }
        public DateTimeOffset Timestamp { get; }
        public string Text { get; }
        public string? ImageContentType { get; }
        internal string? ImagePath { get; }
        internal object Reader { get; }

        internal WahaMessage(object reader, string group, string id, DateTimeOffset timestamp,
            string text, string? path = null, string? contentType = null)
        {
            Reader = reader;
            Group = group;
            MessageId = id;
            Timestamp = timestamp;
            Text = text;
            ImagePath = path;
            ImageContentType = contentType;
        }

        internal static void ValidateGroup(string group)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(group);
            if (!GroupAddress().IsMatch(group))
            {
                throw new ArgumentException("Expected a WhatsApp group address.", nameof(group));
            }
        }

        [GeneratedRegex(@"\A[0-9]{1,32}(-[0-9]{1,32})?@g\.us\z")]
        private static partial Regex GroupAddress();
    }
}
