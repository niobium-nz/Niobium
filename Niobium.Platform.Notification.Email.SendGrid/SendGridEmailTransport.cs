using Microsoft.Extensions.Options;
using System.Net.Http.Headers;
using System.Text;

namespace Niobium.Platform.Notification.Email.SendGrid
{
    /// <summary>One host-configured SendGrid submission client. A provider acceptance is not
    /// evidence of delivery. A lost response is uncertain; caller policy owns any reconciliation.</summary>
    public sealed class SendGridEmailTransport(HttpClient client, IOptions<SendGridEmailOptions> options)
    {
        public async Task<OperationResult> SendAsync(SendGridEmailRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            string key = options.Value.ApiKey;
            SendGridEmailOptions.ValidateKey(key);
            using HttpRequestMessage message = new(HttpMethod.Post, "https://api.sendgrid.com/v3/mail/send")
            {
                Content = new StringContent(JsonMarshaller.Marshall(request, JsonMarshallingFormat.SnakeCase),
                    Encoding.UTF8, "application/json")
            };
            message.Headers.Authorization = new AuthenticationHeaderValue(AuthenticationScheme.BearerLoginScheme, key);
            using HttpResponseMessage response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            // Never return arbitrary provider bodies (which can contain personal data or request details).
            return response.IsSuccessStatusCode ? OperationResult.Success : new OperationResult((int)response.StatusCode);
        }
    }
}
