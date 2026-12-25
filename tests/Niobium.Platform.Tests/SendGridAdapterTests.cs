using Microsoft.Extensions.DependencyInjection;
using Niobium.Platform.Notification;
using Niobium.Platform.Notification.Email.SendGrid;
using System.Net;
using System.Text.Json;

namespace Niobium.Platform.Tests
{
    [TestClass]
    public sealed class SendGridAdapterTests
    {
        private sealed class Wire(string key, HttpStatusCode status) : DelegatingHandler
        {
            public int Calls;
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Calls++;
                Assert.AreEqual("https://api.sendgrid.com/v3/mail/send", request.RequestUri!.AbsoluteUri);
                Assert.AreEqual("Bearer", request.Headers.Authorization!.Scheme);
                Assert.AreEqual(key, request.Headers.Authorization.Parameter);
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                var root = json.RootElement;
                Assert.AreEqual("fixture-template", root.GetProperty("template_id").GetString());
                Assert.AreEqual("fixture-value", root.GetProperty("personalizations")[0]
                    .GetProperty("dynamic_template_data").GetProperty("fixture").GetString());
                Assert.AreEqual("inline", root.GetProperty("attachments")[0].GetProperty("disposition").GetString());
                Assert.AreEqual("cid", root.GetProperty("attachments")[0].GetProperty("content_id").GetString());
                return new HttpResponseMessage(status) { Content = new StringContent("private fixture details") };
            }
        }

        [TestMethod]
        public async Task SeparateHostsHaveSeparateKeysAndRetainTheTemplateWireFormat()
        {
            using Wire first = new("fixture-one", HttpStatusCode.Accepted);
            using Wire second = new("fixture-two", HttpStatusCode.Redirect);
            ServiceCollection a = new();
            ServiceCollection b = new();
            a.AddSendGridEmailTransport(options => options.ApiKey = "fixture-one");
            b.AddSendGridEmailTransport(options => options.ApiKey = "fixture-two");
            a.AddHttpClient(typeof(SendGridEmailTransport).Name).AddHttpMessageHandler(() => first);
            b.AddHttpClient(typeof(SendGridEmailTransport).Name).AddHttpMessageHandler(() => second);
            await using ServiceProvider hostA = a.BuildServiceProvider();
            await using ServiceProvider hostB = b.BuildServiceProvider();
            SendGridEmailRequest request = new()
            {
                From = new() { Email = "sender@example.invalid" },
                Personalizations = [new() { To = [new() { Email = "receiver@example.invalid" }],
                    Subject = "fixture", DynamicTemplateData = new Dictionary<string, object> { ["fixture"] = "fixture-value" } }],
                TemplateId = "fixture-template", Attachments = [],
            };
            using MemoryStream image = new([255,216,255,1]);
            await request.AddAttachmentAsync(image, "image.jpg", "image/jpeg", SendGridEmailAttachmentDisposition.Inline, "cid");
            var accepted = await hostA.GetRequiredService<SendGridEmailTransport>().SendAsync(request);
            var redirect = await hostB.GetRequiredService<SendGridEmailTransport>().SendAsync(request);
            Assert.IsTrue(accepted.IsSuccess);
            Assert.IsFalse(redirect.IsSuccess);
            Assert.IsNull(redirect.Reference);
            Assert.AreEqual(1, first.Calls);
            Assert.AreEqual(1, second.Calls);
            Assert.IsFalse(typeof(INotificationChannel).Assembly.GetTypes().Any(t => t.Name.StartsWith("SendGrid", StringComparison.Ordinal)));
            Assert.IsFalse(typeof(INotificationChannel).Assembly.GetReferencedAssemblies()
                .Any(a => a.Name!.Contains("SendGrid", StringComparison.Ordinal)));
        }
    }
}
