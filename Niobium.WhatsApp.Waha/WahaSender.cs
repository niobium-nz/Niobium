using System.Security.Cryptography;
using System.Text.Json;

namespace Niobium.WhatsApp.Waha
{
    internal sealed class WahaSender(HttpClient client, string key) : WahaSession(client, key), IWahaReceiptSender
    {
        public Task SendTextAsync(string group, string text, CancellationToken token)
            => SendTextWithReceiptAsync(group, text, token);

        public Task<WahaSendReceipt> SendTextWithReceiptAsync(string group, string text, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(text);
            return SendAsync("sendText", group, new { session = "default", chatId = group, text, linkPreview = false }, token);
        }

        public Task SendImageAsync(string group, WahaImage image, string caption, CancellationToken token)
            => SendImageWithReceiptAsync(group, image, caption, token);

        public Task<WahaSendReceipt> SendImageWithReceiptAsync(string group, WahaImage image, string caption, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(image);
            ArgumentNullException.ThrowIfNull(caption);
            return SendAsync("sendImage", group, new
            {
                session = "default",
                chatId = group,
                caption,
                file = new
                {
                    mimetype = image.ContentType,
                    filename = image.ContentType == "image/png" ? "image.png" : "image.jpg",
                    data = image.Bytes
                }
            }, token);
        }

        private async Task<WahaSendReceipt> SendAsync<T>(string path, string group, T request, CancellationToken token)
        {
            WahaMessage.ValidateGroup(group);
            JsonElement result = await PostAsync(path, request, token);
            JsonElement receipt = result.Field("key");
            string? id = receipt.Text("id");
            if (receipt.Text("remoteJid") != group || receipt.Field("fromMe").ValueKind != JsonValueKind.True
                || string.IsNullOrWhiteSpace(id))
            {
                throw new WahaException();
            }

            // Schema-tagged JSON framing prevents delimiter ambiguity. The raw
            // address and message key are not exported or written to diagnostics.
            byte[] identity = JsonSerializer.SerializeToUtf8Bytes(new[] { "NOWEB-v1", group, id });
            return new WahaSendReceipt(Convert.ToHexStringLower(SHA256.HashData(identity)));
        }
    }
}
