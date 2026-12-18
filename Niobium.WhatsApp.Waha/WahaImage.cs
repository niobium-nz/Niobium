namespace Niobium.WhatsApp.Waha
{
    public sealed class WahaImage
    {
        internal const int Limit = 8 * 1024 * 1024;
        private readonly byte[] bytes;
        public string ContentType { get; }
        public ReadOnlyMemory<byte> Bytes => bytes;

        public WahaImage(string contentType, ReadOnlySpan<byte> data)
        {
            bool supported = contentType switch
            {
                "image/png" => IsPng(data),
                "image/jpeg" => data.Length > 3 && data[0] == 0xff && data[1] == 0xd8 && data[2] == 0xff,
                _ => false
            };
            if (!supported || data.Length > Limit)
            {
                throw new ArgumentException("Expected a bounded JPEG or PNG image.", nameof(data));
            }

            ContentType = contentType;
            bytes = data.ToArray();
        }

        internal static bool IsPng(ReadOnlySpan<byte> data) =>
            data.Length > 8 && data.StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]);
    }
}
