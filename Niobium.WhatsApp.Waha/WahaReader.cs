using System.Net;
using System.Text.Json;

namespace Niobium.WhatsApp.Waha
{
    internal sealed class WahaReader(HttpClient client, string key) : WahaSession(client, key), IWahaReader, IWahaReaderSessionEvidence
    {
        private readonly object binding = new();

        public async Task<WahaReaderSessionObservation> ObserveAccountAsync(string expectedFingerprint, CancellationToken token = default)
        {
            WahaRetainedTransport.RequireDigest(expectedFingerprint);
            await VerifyRuntimeAsync(token);
            var state = await GetStatusAsync(token);
            if (state is not (WahaSessionState.Working or WahaSessionState.ScanQrCode))
                return new(state, false);

            // Only the selected local session's own metadata is read. If the
            // engine no longer exposes its identity (often at QR-needed),
            // record the account as unverified; never infer it from a slot.
            async Task<bool> ExactAccountAsync()
            {
                var (status, me) = await GroupJsonAsync(HttpMethod.Get, "sessions/default/me", null, token);
                return status == HttpStatusCode.OK && me.Text("id") is string id
                    && WahaRetainedTransport.Participant(id)
                    && WahaRetainedTransport.AccountFingerprint(id) == expectedFingerprint;
            }

            if (!await ExactAccountAsync() || await GetStatusAsync(token) != state || !await ExactAccountAsync())
                return new(WahaSessionState.Unavailable, false);
            return new(state, true);
        }

        public WahaMessage? ReadMessage(ReadOnlyMemory<byte> json, string expectedGroup)
        {
            WahaMessage.ValidateGroup(expectedGroup);
            if (json.Length > 2 * 1024 * 1024)
            {
                throw new WahaException();
            }

            JsonElement envelope = WahaJson.Parse(json);
            JsonElement payload = envelope.Field("payload");
            if (envelope.Text("event") != "message" || envelope.Text("session") != "default"
                || payload.Text("from") != expectedGroup || payload.Field("fromMe").ValueKind != JsonValueKind.False
                || payload.Field("isGroupStatus").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False))
            {
                return null;
            }

            string? id = payload.Text("id");
            JsonElement time = payload.Field("timestamp");
            if (string.IsNullOrWhiteSpace(id) || time.ValueKind != JsonValueKind.Number
                || !time.TryGetInt64(out long seconds) || seconds is < 1 or > 253402300799)
            {
                throw new WahaException();
            }

            DateTimeOffset timestamp = DateTimeOffset.FromUnixTimeSeconds(seconds);
            string text = payload.Text("body") ?? string.Empty;
            JsonElement media = payload.Field("media");
            JsonElement details = payload.Field("_data");
            JsonElement message = details.Field("message");
            if (payload.Field("viewOnce").ValueKind == JsonValueKind.True
                || message.Field("viewOnceMessage").ValueKind == JsonValueKind.Object
                || message.Field("viewOnceMessageV2").ValueKind == JsonValueKind.Object
                || message.Field("viewOnceMessageV2Extension").ValueKind == JsonValueKind.Object)
            {
                return null;
            }

            if (payload.Field("hasMedia").ValueKind == JsonValueKind.False
                && media.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                && message.Field("imageMessage").ValueKind == JsonValueKind.Undefined)
            {
                return string.IsNullOrWhiteSpace(text) ? null : new WahaMessage(binding, expectedGroup, id, timestamp, text);
            }

            JsonElement photo = message.Field("imageMessage");
            if (payload.Field("hasMedia").ValueKind != JsonValueKind.True || photo.ValueKind != JsonValueKind.Object
                || photo.Field("viewOnce").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False))
            {
                return null;
            }

            JsonElement source = details.Field("key");
            string? fileId = source.Text("id");
            string? mime = media.Text("mimetype");
            if (source.Text("remoteJid") != expectedGroup || source.Field("fromMe").ValueKind != JsonValueKind.False
                || fileId is not { Length: > 0 and <= 180 }
                || fileId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))
                || mime is not ("image/jpeg" or "image/png") || photo.Text("mimetype") != mime
                || (photo.Text("caption") ?? string.Empty) != text)
            {
                throw new WahaException();
            }

            // Accept only the exact vendor file name. Never forward a URL from the event.
            string? url = media.Text("url");
            string[] extensions = mime == "image/png" ? ["png"] : ["jpg", "jpeg"];
            foreach (string ext in extensions)
            {
                string path = $"files/default/{fileId}.{ext}";
                if (url == $"http://localhost:{Port}/api/{path}" || url == $"http://127.0.0.1:{Port}/api/{path}")
                {
                    return new WahaMessage(binding, expectedGroup, id, timestamp, text, path, mime);
                }
            }
            throw new WahaException();
        }

        public async Task<WahaImage> DownloadImageAsync(WahaMessage message, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(message);
            if (message.Reader != binding || message.ImagePath is null || message.ImageContentType is null)
            {
                throw new ArgumentException("Expected an image event from this reader.", nameof(message));
            }

            byte[] bytes = await DownloadAsync(message.ImagePath, message.ImageContentType, WahaImage.Limit, token);
            return new WahaImage(message.ImageContentType, bytes);
        }
    }
}
