using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Niobium.WhatsApp.Waha;
using Niobium.SNS;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class WahaReceiptTests
{
    const string Group = "1000-11@g.us";
    const string OtherGroup = "1000-12@g.us";
    private static readonly byte[] Jpeg = [255, 216, 255, 1];

    private sealed class Wire : DelegatingHandler
    {
        public string Id = "opaque-receipt";
        public string? ResponseGroup;
        public bool FromMe = true;
        public bool LoseResponse;
        public List<string> Paths { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("127.0.0.1", request.RequestUri!.Host);
            Assert.AreEqual("synthetic-key", request.Headers.GetValues("X-Api-Key").Single());
            Assert.IsFalse(request.Headers.ExpectContinue ?? false);
            Paths.Add(request.RequestUri.AbsolutePath);
            if (LoseResponse)
                throw new IOException("synthetic lost reply");
            using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            string group = body.RootElement.GetProperty("chatId").GetString()!;
            Assert.AreEqual("default", body.RootElement.GetProperty("session").GetString());
            return new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = System.Net.Http.Json.JsonContent.Create(new { key = new { remoteJid = ResponseGroup ?? group, fromMe = FromMe, id = Id } })
            };
        }
    }

    private static ServiceProvider Host(Wire wire)
    {
        ServiceCollection services = new();
        services.AddWahaReceiptSender("synthetic-key");
        services.AddHttpClient(typeof(IWahaSender).FullName!).AddHttpMessageHandler(() => wire);
        return services.BuildServiceProvider();
    }

    [TestMethod]
    public async Task BothOperationsSurfaceOnlyValidatedScopedIdentityAndLegacyStillWorks()
    {
        using Wire wire = new();
        await using var provider = Host(wire);
        IWahaReceiptSender sender = provider.GetRequiredService<IWahaReceiptSender>();
        IWahaSender legacy = provider.GetRequiredService<IWahaSender>();
        var first = await sender.SendTextWithReceiptAsync(Group, "same payload");
        string expected = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new[] { "NOWEB-v1", Group, wire.Id })));
        Assert.AreEqual(expected, first.ProviderIdentitySha256);
        var image = await sender.SendImageWithReceiptAsync(Group, new("image/jpeg", Jpeg), "");
        Assert.AreEqual(first.ProviderIdentitySha256, image.ProviderIdentitySha256);
        wire.Id = "another-id";
        var second = await sender.SendTextWithReceiptAsync(Group, "same payload");
        Assert.AreNotEqual(first.ProviderIdentitySha256, second.ProviderIdentitySha256);
        var another = await sender.SendTextWithReceiptAsync(OtherGroup, "same payload");
        Assert.AreNotEqual(another.ProviderIdentitySha256, second.ProviderIdentitySha256);
        await legacy.SendTextAsync(Group, "legacy");
        CollectionAssert.AreEqual(new[] { "/api/sendText", "/api/sendImage", "/api/sendText", "/api/sendText", "/api/sendText" }, wire.Paths);
        Assert.IsFalse(JsonSerializer.Serialize(first).Contains("opaque-receipt", StringComparison.Ordinal));
        Assert.IsFalse(JsonSerializer.Serialize(first).Contains(Group, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task WrongGroupForeignSenderBlankOrLostResponseNeverProduceReceiptOrRetry()
    {
        using Wire wire = new();
        await using var provider = Host(wire);
        IWahaReceiptSender sender = provider.GetRequiredService<IWahaReceiptSender>();
        wire.ResponseGroup = OtherGroup;
        await Assert.ThrowsExactlyAsync<WahaException>(() => sender.SendTextWithReceiptAsync(Group, "fixture"));
        wire.ResponseGroup = null;
        wire.FromMe = false;
        await Assert.ThrowsExactlyAsync<WahaException>(() => sender.SendImageWithReceiptAsync(Group, new("image/jpeg", Jpeg), ""));
        wire.FromMe = true;
        wire.Id = "";
        await Assert.ThrowsExactlyAsync<WahaException>(() => sender.SendTextWithReceiptAsync(Group, "fixture"));
        wire.LoseResponse = true;
        await Assert.ThrowsExactlyAsync<WahaException>(() => sender.SendImageWithReceiptAsync(Group, new("image/jpeg", Jpeg), ""));
        Assert.HasCount(4, wire.Paths);
    }

    [TestMethod]
    public async Task NeutralSenderExposesScopedReceiptWithoutReaderOrAdmin()
    {
        using Wire wire = new();
        ServiceCollection services = new();
        services.AddWahaSocialSender("synthetic-key");
        services.AddHttpClient(typeof(IWahaSender).FullName!).AddHttpMessageHandler(() => wire);
        await using ServiceProvider provider = services.BuildServiceProvider();
        ISocialSender sender = provider.GetRequiredService<ISocialSender>();
        Assert.AreEqual(SocialChannel.WhatsApp, sender.Channel);
        Assert.AreEqual(SocialFeatures.SendText | SocialFeatures.SendImage, sender.Features);
        Assert.IsNull(provider.GetService<ISocialInboundReader>());
        Assert.IsNull(provider.GetService<IWahaGroupAdmin>());
        Assert.IsNull(provider.GetService<IWahaExistingLinkInvitation>());
        var destination = new SocialEndpoint(SocialChannel.WhatsApp, Group);
        var receipt = await sender.SendTextAsync(destination, "fixture");
        Assert.AreEqual(64, receipt.ProviderIdentitySha256.Length);
        var image = await sender.SendImageAsync(destination, new SocialMediaContent("image/jpeg", Jpeg), "");
        Assert.AreEqual(receipt.ProviderIdentitySha256, image.ProviderIdentitySha256);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => sender.SendTextAsync(new(SocialChannel.Facebook, Group), "wrong"));
        wire.LoseResponse = true;
        var error = await Assert.ThrowsExactlyAsync<SocialException>(() => sender.SendTextAsync(destination, "lost"));
        Assert.AreEqual(SocialFailure.SendUnconfirmed, error.Reason);
        Assert.HasCount(3, wire.Paths);
    }

    [TestMethod]
    public void ReceiptModeDoesNotRegisterAnotherRuntimeOrReader()
    {
        ServiceCollection services = new();
        services.AddWahaReceiptSender("synthetic-key");
        Assert.ThrowsExactly<InvalidOperationException>(() => services.AddWahaSender("another"));
        Assert.ThrowsExactly<InvalidOperationException>(() => services.AddWahaReceiptSender("another"));
        Assert.IsFalse(services.Any(s => s.ServiceType == typeof(IWahaReader)));
    }
}
