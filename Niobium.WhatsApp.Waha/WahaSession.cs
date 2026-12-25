using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Niobium.WhatsApp.Waha
{
    internal abstract class WahaSession(HttpClient client, string apiKey) : IWahaSession
    {
        private const string Session = "sessions/default";
        private const int JsonLimit = 256 * 1024;
        protected int Port => client.BaseAddress!.Port;

        public async Task VerifyRuntimeAsync(CancellationToken token)
        {
            JsonElement runtime = await GetJsonAsync("server/version", token);
            if (runtime.Text("version") != "2026.11.1" || runtime.Text("engine") != "NOWEB")
            {
                throw new WahaException();
            }
        }

        public async Task<WahaSessionState> GetStatusAsync(CancellationToken token)
        {
            Response response = await RequestAsync(HttpMethod.Get, Session, null, "application/json", JsonLimit, token);
            if (response.Status == HttpStatusCode.NotFound)
            {
                return WahaSessionState.Missing;
            }
            if (response.Status == HttpStatusCode.ServiceUnavailable)
            {
                return WahaSessionState.Unavailable;
            }

            JsonElement session = response.Json();
            if (session.Text("name") != "default")
            {
                throw new WahaException();
            }

            return session.Text("status") switch
            {
                "STOPPED" => WahaSessionState.Stopped,
                "STARTING" => WahaSessionState.Starting,
                "SCAN_QR_CODE" => WahaSessionState.ScanQrCode,
                "WORKING" => WahaSessionState.Working,
                "FAILED" => WahaSessionState.Failed,
                _ => throw new WahaException()
            };
        }

        public async Task<byte[]> GetQrPngAsync(CancellationToken token)
        {
            WahaSessionState state = await GetStatusAsync(token);
            if (state != WahaSessionState.ScanQrCode)
            {
                throw new WahaException();
            }

            byte[] bytes = await DownloadAsync("default/auth/qr", "image/png", JsonLimit, token);
            return WahaImage.IsPng(bytes) ? bytes : throw new WahaException();
        }

        public async Task CreateStoppedAsync(CancellationToken token)
        {
            JsonElement result = await PostAsync("sessions", new
            {
                name = "default",
                start = false,
                config = new { noweb = new { store = new { enabled = false } } }
            }, token);
            if (result.Text("name") != "default" || result.Text("status") != "STOPPED")
            {
                throw new WahaException();
            }
        }

        public Task StartAsync(CancellationToken token) => TransitionAsync("start", token);
        public Task StopAsync(CancellationToken token) => TransitionAsync("stop", token);

        private async Task TransitionAsync(string operation, CancellationToken token)
        {
            // A null body lets the HTTP/1.1 transport retry after a lost response.
            // Keep the wire body empty while marking the request as submitted.
            Response result = await RequestAsync(HttpMethod.Post, $"{Session}/{operation}",
                new ByteArrayContent([]), "application/json", JsonLimit, token);
            result.EnsureSuccess();
        }

        private async Task<JsonElement> GetJsonAsync(string path, CancellationToken token)
        {
            Response result = await RequestAsync(HttpMethod.Get, path, null, "application/json", JsonLimit, token);
            return result.Json();
        }

        protected async Task<JsonElement> PostAsync<T>(string path, T body, CancellationToken token)
        {
            Response result = await RequestAsync(HttpMethod.Post, path, JsonContent.Create(body), "application/json", JsonLimit, token);
            return result.Json();
        }

        // Group-admin opt-in preserves the HTTP refusal status without retaining
        // or logging provider error bodies. Existing session/sender behavior is unchanged.
        protected async Task<(HttpStatusCode Status, JsonElement Data)> GroupJsonAsync(HttpMethod method,
            string path, HttpContent? body, CancellationToken token)
        {
            Response result = await RequestAsync(method, path, body, "application/json", JsonLimit, token);
            return result.Status == HttpStatusCode.OK ? (result.Status, result.Json()) : (result.Status, default);
        }

        protected async Task<byte[]> DownloadAsync(string path, string expected, int limit, CancellationToken token)
        {
            Response result = await RequestAsync(HttpMethod.Get, path, null, expected, limit, token);
            result.EnsureSuccess();
            return result.Bytes;
        }

        private async Task<Response> RequestAsync(HttpMethod method, string path, HttpContent? body, string accept,
            int limit, CancellationToken token)
        {
            using HttpRequestMessage request = new(method, path) { Content = body };
            request.Headers.Add("Accept", accept);
            request.Headers.Add("X-Api-Key", apiKey);
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(client.Timeout);
            try
            {
                using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                if (!response.IsSuccessStatusCode)
                {
                    return new Response(response.StatusCode, []);
                }

                if (response.StatusCode != HttpStatusCode.NoContent &&
                    !string.Equals(response.Content.Headers.ContentType?.MediaType, accept, StringComparison.OrdinalIgnoreCase))
                {
                    throw new WahaException();
                }

                await response.Content.LoadIntoBufferAsync(limit, deadline.Token);
                byte[] bytes = await response.Content.ReadAsByteArrayAsync(deadline.Token);
                return new Response(response.StatusCode, bytes);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw new OperationCanceledException(token);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
            {
                throw new WahaException();
            }
        }

        private sealed class Response(HttpStatusCode status, byte[] bytes)
        {
            internal HttpStatusCode Status => status;
            internal byte[] Bytes => bytes;

            internal void EnsureSuccess()
            {
                if (status is not (HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.NoContent))
                {
                    throw new WahaException();
                }
            }

            internal JsonElement Json()
            {
                EnsureSuccess();
                return WahaJson.Parse(bytes);
            }
        }
    }

    internal static class WahaJson
    {
        internal static JsonElement Parse(ReadOnlyMemory<byte> bytes)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
                return document.RootElement.Clone();
            }
            catch (JsonException)
            {
                throw new WahaException();
            }
        }

        internal static JsonElement Field(this JsonElement value, string name) =>
            value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement property) ? property : default;

        internal static string? Text(this JsonElement value, string name)
        {
            JsonElement field = value.Field(name);
            return field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        }
    }
}
