using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Niobium.WhatsApp.Waha;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class WahaExistingLinkInvitationTests
{
    private const string Slot="im-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",Group="12345@g.us",Phone="+12025550100",Code="FictionalInviteCode";
    private static readonly string Fingerprint=Hash("900@c.us"),LinkDigest=Hash("https://chat.whatsapp.com/"+Code);
    private static readonly WahaExistingLinkRequest Request=new(Group,Fingerprint,LinkDigest,Phone);
    private static string Hash(string value)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private sealed class Wire:DelegatingHandler
    {
        internal bool Stopped,WrongOwner,ChangedOwner,NotAdmin,WrongLink,ContactLid,MissingPn,Member,Invalid,Lost,WrongReceipt;
        internal int MeReads,Sends,Reads;
        internal List<string> Paths=[];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
        {
            Assert.AreEqual("127.0.0.1",req.RequestUri!.Host);Assert.AreEqual("fixture-key",req.Headers.GetValues("X-Api-Key").Single());
            string path=Uri.UnescapeDataString(req.RequestUri.PathAndQuery);Paths.Add(path);
            HttpContent body;
            if(req.Method==HttpMethod.Post)
            {
                Assert.AreEqual("/api/sendText",path);
                Sends++;
                using var json=JsonDocument.Parse(await req.Content!.ReadAsByteArrayAsync(token));
                var p=json.RootElement;
                Assert.AreEqual(4,p.EnumerateObject().Count());
                Assert.AreEqual(Slot,p.GetProperty("session").GetString());
                Assert.AreEqual(Phone[1..]+"@c.us",p.GetProperty("chatId").GetString());
                Assert.AreEqual("You are invited to join this WhatsApp group if you wish: https://chat.whatsapp.com/"+Code,p.GetProperty("text").GetString());
                Assert.IsFalse(p.GetProperty("linkPreview").GetBoolean());
                if(Lost)throw new IOException("fictional lost response");
                return new(HttpStatusCode.Created){Content=JsonContent.Create(new{key=new{id="fixture-receipt",remoteJid=WrongReceipt?"999@lid":Phone[1..]+"@s.whatsapp.net",fromMe=true}})};
            }
            Assert.AreEqual(HttpMethod.Get,req.Method);Reads++;
            if(path=="/api/server/version")body=JsonContent.Create(new{version="2026.11.1",engine="NOWEB"});
            else if(path=="/api/sessions/"+Slot)body=JsonContent.Create(new{name=Slot,status=Stopped?"STOPPED":"WORKING",config=new{noweb=new{store=new{enabled=false}},webhooks=Array.Empty<string>()}});
            else if(path=="/api/sessions/"+Slot+"/me")
            {MeReads++;body=JsonContent.Create(new{id=WrongOwner||ChangedOwner&&MeReads>=2?"901@c.us":"900@s.whatsapp.net",lid="901@lid"});}
            else if(path=="/api/"+Slot+"/groups/"+Group+"/participants/v2")
                body=JsonContent.Create(new[]{new{id="901@lid",pn=(string?)"900@c.us",role=NotAdmin?"participant":"admin"},
                    new{id="902@lid",pn=MissingPn?null:Member?Phone[1..]+"@c.us":"903@c.us",role="participant"}});
            else if(path=="/api/"+Slot+"/groups/"+Group+"/invite-code")
                body=new StringContent(WrongLink?"OtherFictionalCode":Code,Encoding.UTF8,"text/html");
            else if(path=="/api/contacts/check-exists?phone="+Phone[1..]+"&session="+Slot)
                body=Invalid?JsonContent.Create(new{numberExists=false}):JsonContent.Create(new{numberExists=true,chatId=ContactLid?"902@lid":Phone[1..]+"@c.us"});
            else throw new AssertFailedException("Unexpected provider action");
            return new(HttpStatusCode.OK){Content=body};
        }
    }
    private static ServiceProvider Host(Wire wire)
    {
        var s=new ServiceCollection().AddWahaExistingLinkInvitation("fixture-key",Slot);
        s.AddHttpClient(typeof(IWahaExistingLinkInvitation).FullName!).AddHttpMessageHandler(()=>wire);
        return s.BuildServiceProvider();
    }

    [TestMethod]
    public async Task ExactProviderReadThenOneFixedPrivateLinkSendWithVerifiedReceipt()
    {
        using var wire=new Wire();await using var host=Host(wire);
        var invitation=host.GetRequiredService<IWahaExistingLinkInvitation>();
        Assert.IsFalse(invitation is IWahaSender);Assert.IsFalse(invitation is IWahaSession);Assert.IsFalse(invitation is IWahaGroupAdmin);
        var observation=await invitation.ObserveAsync(Request);
        Assert.AreEqual(WahaInvitationEligibility.Eligible,observation.Eligibility);Assert.IsTrue(observation.OwningIdentityVerified);
        Assert.AreEqual(0,wire.Sends);
        int rechecks=0;
        var result=await invitation.SubmitOnceAsync(Request,_=>{rechecks++;Assert.AreEqual(0,wire.Sends);return Task.FromResult(true);});
        Assert.AreEqual(WahaInvitationOutcome.Accepted,result.Outcome);Assert.AreEqual(64,result.ReceiptDigest!.Length);
        Assert.AreEqual(1,wire.Sends);Assert.AreEqual(1,rechecks);
        Assert.AreEqual("/api/sendText",wire.Paths[^1]);
        Assert.IsFalse(wire.Paths.Any(p=>p.Contains("revoke",StringComparison.Ordinal)||p.Contains("/add",StringComparison.Ordinal)||p.Contains("/start",StringComparison.Ordinal)));
    }
    [TestMethod]
    public async Task ProviderAccountLinkMemberAndLidAmbiguityPreventAnySend()
    {
        foreach(var (wire,eligibility) in new (Wire,WahaInvitationEligibility)[]
        {
            (new(){Stopped=true},WahaInvitationEligibility.PermissionDenied),
            (new(){WrongOwner=true},WahaInvitationEligibility.PermissionDenied),
            (new(){ChangedOwner=true},WahaInvitationEligibility.PermissionDenied),
            (new(){NotAdmin=true},WahaInvitationEligibility.PermissionDenied),
            (new(){WrongLink=true},WahaInvitationEligibility.PermissionDenied),
            (new(){MissingPn=true},WahaInvitationEligibility.UncertainContact),
            (new(){ContactLid=true},WahaInvitationEligibility.UncertainContact),
            (new(){Member=true},WahaInvitationEligibility.AlreadyMember),
            (new(){Invalid=true},WahaInvitationEligibility.InvalidContact)
        })
        {
            using(wire)
            {
                await using var host=Host(wire);var capability=host.GetRequiredService<IWahaExistingLinkInvitation>();
                Assert.AreEqual(eligibility,(await capability.ObserveAsync(Request)).Eligibility);
                Assert.AreEqual(WahaInvitationOutcome.RefusedBeforeSubmit,(await capability.SubmitOnceAsync(Request,_=>Task.FromResult(true))).Outcome);
                Assert.AreEqual(0,wire.Sends);
            }
        }
    }
    [TestMethod]
    public async Task ChangedClaimAndUncertainProviderResponsesNeverBecomeAccepted()
    {
        foreach(var wire in new[]{new Wire{Lost=true},new Wire{WrongReceipt=true}})
        {
            using(wire)
            {
                await using var host=Host(wire);var capability=host.GetRequiredService<IWahaExistingLinkInvitation>();
                Assert.AreEqual(WahaInvitationOutcome.RefusedBeforeSubmit,(await capability.SubmitOnceAsync(Request,_=>Task.FromResult(false))).Outcome);
                Assert.AreEqual(0,wire.Sends);
                var unknown=await capability.SubmitOnceAsync(Request,_=>Task.FromResult(true));
                Assert.AreEqual(WahaInvitationOutcome.Unknown,unknown.Outcome);Assert.IsNull(unknown.ReceiptDigest);Assert.AreEqual(1,wire.Sends);
            }
        }
    }
    [TestMethod]
    public void ExistingLinkCapabilityCannotBeRegisteredWithGeneralSenderOrReader()
    {
        var s=new ServiceCollection().AddWahaExistingLinkInvitation("fixture-key",Slot);
        Assert.ThrowsExactly<InvalidOperationException>(()=>s.AddWahaSender("fixture-key"));
        Assert.ThrowsExactly<InvalidOperationException>(()=>s.AddWahaReader("fixture-key"));
        Assert.ThrowsExactly<InvalidOperationException>(()=>s.AddWahaGroupAdmin("fixture-key"));
        Assert.ThrowsExactly<InvalidOperationException>(()=>new ServiceCollection().AddWahaSender("fixture-key").AddWahaExistingLinkInvitation("fixture-key",Slot));
    }
}
