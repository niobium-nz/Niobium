using System.Text.Json;

namespace Niobium.WhatsApp.Waha
{
    internal sealed class WahaSender(HttpClient client, string key) : WahaSession(client, key), IWahaSender
    {
        public Task SendTextAsync(string group, string text, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(text);
            return SendAsync("sendText", group, new { session = "default", chatId = group, text, linkPreview = false }, token);
        }

        public Task SendImageAsync(string group, WahaImage image, string caption, CancellationToken token)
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

        private async Task SendAsync<T>(string path, string group, T request, CancellationToken token)
        {
            WahaMessage.ValidateGroup(group);
            JsonElement result = await PostAsync(path, request, token);
            JsonElement receipt = result.Field("key");
            if (receipt.Text("remoteJid") != group || receipt.Field("fromMe").ValueKind != JsonValueKind.True
                || string.IsNullOrWhiteSpace(receipt.Text("id")))
            {
                throw new WahaException();
            }
        }
    }
}
