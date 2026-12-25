using Niobium.SNS;

namespace Niobium.WhatsApp.Waha
{
    internal sealed class WahaSocialReader(IWahaReader reader) : ISocialInboundReader
    {
        private readonly object binding = new();
        private sealed class MediaReference(object owner, WahaMessage message) : SocialMediaReference
        {
            internal object Owner { get; } = owner;
            internal WahaMessage Message { get; } = message;
        }

        public SocialChannel Channel => SocialChannel.WhatsApp;
        public SocialFeatures Features => SocialFeatures.InboundEvent | SocialFeatures.MediaDownload;

        public SocialPublication? ReadEvent(ReadOnlyMemory<byte> envelope, SocialEndpoint expectedSource)
        {
            RequireChannel(expectedSource);
            try
            {
                var message = reader.ReadMessage(envelope, expectedSource.Id);
                if (message == null)
                    return null;
                SocialMediaReference[] media = message.ImageContentType == null ? [] : [new MediaReference(binding, message)];
                return new(expectedSource, message.MessageId, message.Timestamp, message.Text, null, media, false);
            }
            catch (WahaException) { throw new SocialException(SocialFailure.Response); }
        }

        public async Task<SocialMediaContent> DownloadAsync(SocialMediaReference reference, CancellationToken cancellationToken = default)
        {
            if (reference is not MediaReference media || media.Owner != binding)
                throw new ArgumentException("Expected media from the selected social reader.", nameof(reference));
            try
            {
                WahaImage image = await reader.DownloadImageAsync(media.Message, cancellationToken);
                return new(image.ContentType, image.Bytes);
            }
            catch (WahaException) { throw new SocialException(SocialFailure.Media); }
        }

        internal static void RequireChannel(SocialEndpoint endpoint)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            if (endpoint.Channel != SocialChannel.WhatsApp)
                throw new ArgumentException("Unexpected social channel.", nameof(endpoint));
        }
    }

    internal sealed class WahaSocialSender(IWahaReceiptSender sender) : ISocialSender
    {
        public SocialChannel Channel => SocialChannel.WhatsApp;
        public SocialFeatures Features => SocialFeatures.SendText | SocialFeatures.SendImage;

        public async Task<SocialSendReceipt> SendTextAsync(SocialEndpoint destination, string text, CancellationToken cancellationToken = default)
        {
            WahaSocialReader.RequireChannel(destination);
            try
            {
                var receipt = await sender.SendTextWithReceiptAsync(destination.Id, text, cancellationToken);
                return new(receipt.ProviderIdentitySha256);
            }
            catch (WahaException) { throw new SocialException(SocialFailure.SendUnconfirmed); }
        }

        public async Task<SocialSendReceipt> SendImageAsync(SocialEndpoint destination, SocialMediaContent image, string caption,
            CancellationToken cancellationToken = default)
        {
            WahaSocialReader.RequireChannel(destination);
            ArgumentNullException.ThrowIfNull(image);
            try
            {
                var receipt = await sender.SendImageWithReceiptAsync(destination.Id, new WahaImage(image.ContentType, image.Bytes.Span),
                    caption, cancellationToken);
                return new(receipt.ProviderIdentitySha256);
            }
            catch (WahaException) { throw new SocialException(SocialFailure.SendUnconfirmed); }
        }
    }
}
