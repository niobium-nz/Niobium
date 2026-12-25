using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Niobium.WhatsApp.Waha;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class WahaGroupAdminTests
{
    private const string Group = "1000-11@g.us";

    private sealed class Wire : DelegatingHandler
    {
        public Queue<(int Status, string Body)> Responses { get; } = [];
        public List<(string Method, string Path, string? Body)> Calls { get; } = [];
        public bool LoseNext;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.AreEqual("127.0.0.1", request.RequestUri!.Host);
            Assert.AreEqual("admin-key-fixture", request.Headers.GetValues("X-Api-Key").Single());
            Assert.IsFalse(request.Headers.ExpectContinue ?? false);
            string? body = request.Content == null ? null : await request.Content.ReadAsStringAsync(token);
            Calls.Add((request.Method.Method, Uri.UnescapeDataString(request.RequestUri.AbsolutePath), body));
            if (LoseNext)
            {
                LoseNext = false;
                throw new IOException("synthetic lost response");
            }
            var reply = Responses.Dequeue();
            return new HttpResponseMessage((HttpStatusCode)reply.Status)
            {
                Content = new StringContent(reply.Body, null, "application/json")
            };
        }
    }

    private static ServiceProvider Host(Wire wire)
    {
        ServiceCollection services = new();
        services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
        services.AddWahaGroupAdmin("admin-key-fixture", 3999);
        services.AddHttpClient(typeof(IWahaGroupAdmin).FullName!).AddHttpMessageHandler(() => wire);
        return services.BuildServiceProvider();
    }

    [TestMethod]
    public async Task TypedReadsPreserveOpaqueLidPhoneAliasAndUnknownRequestTime()
    {
        using Wire wire = new();
        wire.Responses.Enqueue((200, """[{"id":"100@lid","pn":"900@c.us","role":"admin"},{"id":"101@lid","role":"participant"}]"""));
        wire.Responses.Enqueue((200, """[{"requesterId":"200@lid","requesterPn":"901@c.us","addedById":null,"parentGroupId":"300@g.us","requestMethod":"invite_link","timestamp":12},{"requesterId":"201@lid","timestamp":0}]"""));
        await using ServiceProvider host = Host(wire);
        IWahaGroupAdmin admin = host.GetRequiredService<IWahaGroupAdmin>();
        Assert.IsFalse(admin is IWahaSession);
        Assert.IsFalse(admin is IWahaSender);
        Assert.IsFalse(admin is IWahaReader);
        var members = await admin.ReadParticipantsAsync(Group);
        Assert.AreEqual(new WahaGroupParticipant("100@lid", "900@c.us", WahaParticipantRole.Admin), members[0]);
        Assert.IsNull(members[1].PhoneJid);
        var requests = await admin.ReadJoinRequestsAsync(Group);
        Assert.AreEqual(new WahaGroupJoinRequest("200@lid", "901@c.us", null, "300@g.us", "invite_link", 12), requests[0]);
        Assert.IsNull(requests[1].RequestedUnixSeconds);
        CollectionAssert.AreEqual(new[] { "GET /api/default/groups/1000-11@g.us/participants/v2",
            "GET /api/default/groups/1000-11@g.us/participants/join-requests" },
            wire.Calls.Select(c => c.Method + " " + c.Path).ToArray());
        Assert.IsTrue(wire.Calls.All(c => c.Body == null));
    }

    [TestMethod]
    public async Task ApprovalPartialResultsRespectIdentityAndExplicitDenial()
    {
        using Wire wire = new();
        wire.Responses.Enqueue((200, """[{"requesterId":"302@lid","success":false,"error":403},{"requesterId":"301@lid","success":true}]"""));
        await using ServiceProvider host = Host(wire);
        var result = await host.GetRequiredService<IWahaGroupAdmin>().ApproveJoinRequestsAsync(Group, ["301@lid", "302@lid", "303@lid"]);
        Assert.AreEqual(new WahaParticipantOutcome("301@lid", "301@lid", WahaParticipantDecision.Accepted, 200), result[0]);
        Assert.AreEqual(new WahaParticipantOutcome("302@lid", "302@lid", WahaParticipantDecision.Denied, 403), result[1]);
        Assert.AreEqual(new WahaParticipantOutcome("303@lid", null, WahaParticipantDecision.Unknown, null), result[2]);
        Assert.AreEqual("POST", wire.Calls.Single().Method);
        Assert.AreEqual("/api/default/groups/1000-11@g.us/participants/join-requests/approve", wire.Calls.Single().Path);
        using JsonDocument sent = JsonDocument.Parse(wire.Calls.Single().Body!);
        CollectionAssert.AreEqual(new[] { "301@lid", "302@lid", "303@lid" },
            sent.RootElement.GetProperty("participants").EnumerateArray().Select(p => p.GetProperty("id").GetString()).ToArray());
        Assert.AreEqual(1, sent.RootElement.EnumerateObject().Count());
    }

    [TestMethod]
    public async Task RawRemovalStatusMapsOnlyExplicitKnownIdentityAndPreservesRawJid()
    {
        using Wire wire = new();
        wire.Responses.Enqueue((200, """[{"status":"200","jid":"400@s.whatsapp.net","content":{"private":"ignored"}},{"status":"403","jid":"401@lid"},{"status":"503","jid":"402@lid"}]"""));
        await using ServiceProvider host = Host(wire);
        var result = await host.GetRequiredService<IWahaGroupAdmin>().RemoveParticipantsAsync(Group, ["400@c.us", "401@lid", "402@lid"]);
        Assert.AreEqual(new WahaParticipantOutcome("400@c.us", "400@s.whatsapp.net", WahaParticipantDecision.Accepted, 200), result[0]);
        Assert.AreEqual(WahaParticipantDecision.Denied, result[1].Decision);
        Assert.AreEqual(WahaParticipantDecision.Unknown, result[2].Decision);
        Assert.IsFalse(JsonSerializer.Serialize(result).Contains("private", StringComparison.Ordinal));
        Assert.AreEqual("/api/default/groups/1000-11@g.us/participants/remove", wire.Calls.Single().Path);
    }

    [TestMethod]
    public async Task NonAdminAndRevokedAccessAreNotSuccessAndLostResponseNeverRepeats()
    {
        using Wire wire = new();
        wire.Responses.Enqueue((403, """{"error":"secret"}"""));
        wire.Responses.Enqueue((401, """{"error":"secret"}"""));
        wire.Responses.Enqueue((403, """{"error":"secret"}"""));
        await using ServiceProvider host = Host(wire);
        IWahaGroupAdmin admin = host.GetRequiredService<IWahaGroupAdmin>();
        var ex = await Assert.ThrowsExactlyAsync<WahaGroupAccessException>(() => admin.ReadParticipantsAsync(Group));
        Assert.AreEqual(403, ex.StatusCode);
        Assert.IsFalse(ex.Message.Contains("secret"));
        Assert.AreEqual(401, (await admin.ApproveJoinRequestsAsync(Group, ["300@lid"])).Single().StatusCode);
        var denied = (await admin.RemoveParticipantsAsync(Group, ["300@lid"])).Single();
        Assert.AreEqual(WahaParticipantDecision.Denied, denied.Decision);
        Assert.AreEqual(403, denied.StatusCode);
        wire.LoseNext = true;
        var uncertain = (await admin.RemoveParticipantsAsync(Group, ["300@lid"])).Single();
        Assert.AreEqual(WahaParticipantDecision.Unknown, uncertain.Decision);
        Assert.HasCount(4, wire.Calls);
    }

    [TestMethod]
    public async Task AmbiguousIdentityAndMalformedRowsNeverCountAsAccepted()
    {
        using Wire wire = new();
        wire.Responses.Enqueue((200, """[{"requesterId":"500@lid","success":true},{"requesterId":"500@lid","success":true}]"""));
        wire.Responses.Enqueue((200, """[{"jid":"999@lid","status":"200"}]"""));
        wire.Responses.Enqueue((200, """[{"requesterId":"500@lid","success":true,"error":403}]"""));
        wire.Responses.Enqueue((200, """[{"id":"500@lid","role":"admin"},{"id":"500@lid","role":"participant"}]"""));
        await using ServiceProvider host = Host(wire);
        IWahaGroupAdmin admin = host.GetRequiredService<IWahaGroupAdmin>();
        Assert.AreEqual(WahaParticipantDecision.Unknown, (await admin.ApproveJoinRequestsAsync(Group, ["500@lid"])).Single().Decision);
        Assert.AreEqual(WahaParticipantDecision.Unknown, (await admin.RemoveParticipantsAsync(Group, ["500@lid"])).Single().Decision);
        Assert.AreEqual(WahaParticipantDecision.Unknown, (await admin.ApproveJoinRequestsAsync(Group, ["500@lid"])).Single().Decision);
        await Assert.ThrowsExactlyAsync<WahaException>(() => admin.ReadParticipantsAsync(Group));
    }

    [TestMethod]
    public async Task OversizedInventoryAndWrongReadIdentityFailClosed()
    {
        using Wire wire = new();
        wire.Responses.Enqueue((200, JsonSerializer.Serialize(Enumerable.Range(1, 1025).Select(i =>
            new { id = i + "@lid", role = "participant" }))));
        wire.Responses.Enqueue((200, """[{"requesterId":"wrong@group","timestamp":0}]"""));
        await using ServiceProvider host = Host(wire);
        IWahaGroupAdmin admin = host.GetRequiredService<IWahaGroupAdmin>();
        await Assert.ThrowsExactlyAsync<WahaException>(() => admin.ReadParticipantsAsync(Group));
        await Assert.ThrowsExactlyAsync<WahaException>(() => admin.ReadJoinRequestsAsync(Group));
    }

    [TestMethod]
    public async Task BoundsAndSeparateOperatorRoleRejectBeforeTransport()
    {
        using Wire wire = new();
        await using ServiceProvider host = Host(wire);
        IWahaGroupAdmin admin = host.GetRequiredService<IWahaGroupAdmin>();
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => admin.RemoveParticipantsAsync(Group, []));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => admin.RemoveParticipantsAsync(Group, ["1@c.us", "1@s.whatsapp.net"]));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => admin.ApproveJoinRequestsAsync(Group, ["foreign/path@lid"]));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => admin.ApproveJoinRequestsAsync(Group, Enumerable.Range(1, 21).Select(i => i + "@lid").ToArray()));
        Assert.IsEmpty(wire.Calls);
        var services = new ServiceCollection().AddWahaGroupAdmin("admin-key");
        Assert.ThrowsExactly<InvalidOperationException>(() => services.AddWahaReader("reader-key"));
        Assert.ThrowsExactly<InvalidOperationException>(() => services.AddWahaSender("sender-key"));
        Assert.ThrowsExactly<InvalidOperationException>(() => services.AddWahaReceiptSender("sender-key"));
        Assert.ThrowsExactly<InvalidOperationException>(() => new ServiceCollection().AddWahaSender("sender-key").AddWahaGroupAdmin("admin-key"));
        Assert.ThrowsExactly<InvalidOperationException>(() => new ServiceCollection().AddWahaReader("reader-key").AddWahaGroupAdmin("admin-key"));
        Assert.ThrowsExactly<InvalidOperationException>(() => new ServiceCollection().AddWahaReceiptSender("sender-key").AddWahaGroupAdmin("admin-key"));
    }
}
