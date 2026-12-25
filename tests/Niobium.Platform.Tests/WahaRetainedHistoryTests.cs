using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Niobium.WhatsApp.Waha;

namespace Niobium.Platform.Tests;
[TestClass]
public sealed class WahaRetainedHistoryTests
{
    private static readonly DateTimeOffset Start=DateTimeOffset.FromUnixTimeSeconds(100);
    private static readonly DateTimeOffset End=DateTimeOffset.FromUnixTimeSeconds(200);
    private const string Group="100-10@g.us";
    private static readonly string Account=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("900@c.us")));
    private sealed class Wire : DelegatingHandler
    {
        public string Rows="[]";
        public bool ChangedIdentity;
        public int Reads,IdentityReads;
        public readonly List<string> Calls=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken token)
        {
            Assert.AreEqual(HttpMethod.Get,r.Method);
            Assert.AreEqual("127.0.0.1",r.RequestUri!.Host);
            Assert.AreEqual("fictional-key",r.Headers.GetValues("X-Api-Key").Single());
            var path=Uri.UnescapeDataString(r.RequestUri.PathAndQuery);Calls.Add(path);
            string body;
            if(path=="/api/server/version")body="""{"version":"2026.11.1","engine":"NOWEB"}""";
            else if(path=="/api/sessions/default")body="""{"name":"default","status":"WORKING"}""";
            else if(path=="/api/sessions/default/me")
            {
                IdentityReads++;
                body=ChangedIdentity&&IdentityReads>1?"""{"id":"901@c.us"}""":"""{"id":"900@s.whatsapp.net"}""";
            }
            else
            {
                Reads++;
                StringAssert.StartsWith(path,"/api/default/chats/100-10@g.us/messages?");
                StringAssert.Contains(path,"&merge=false&downloadMedia=false");
                StringAssert.Contains(path,"filter.timestamp.gte=100");StringAssert.Contains(path,"filter.timestamp.lte=200");
                body=Rows;
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(body,null,"application/json")});
        }
    }
    private static object Row(string rawId="m1",bool outbound=false,string group=Group,long time=150,object? message=null,
        string? body="fiction",bool media=false,bool view=false)
    {
        var direction=outbound?"true":"false";
        return new { id=direction+"_"+group+"_"+rawId+"_901@lid",timestamp=time,from=group,fromMe=outbound,body,hasMedia=media,
            media=media?new{url=(string?)null,mimetype="image/jpeg"}:null,isGroupStatus=false,
            _data=new{key=new{id=rawId,remoteJid=group,fromMe=outbound,participant="901@lid",isViewOnce=view},message=message??new{conversation=body}}};
    }
    private static ServiceProvider Host(Wire wire,bool outbound=false)
    {
        var services=new ServiceCollection();
        if(outbound)services.AddWahaRetainedTargetHistory("fictional-key");
        else services.AddWahaRetainedReaderHistory("fictional-key");
        services.AddHttpClient((outbound?typeof(IWahaRetainedTargetHistory):typeof(IWahaRetainedReaderHistory)).FullName!).AddHttpMessageHandler(()=>wire);
        return services.BuildServiceProvider();
    }
    [TestMethod]
    public void RetainedCapabilitiesStaySeparateRegardlessOfRegistrationOrder()
    {
        var reader=new ServiceCollection().AddWahaRetainedReaderHistory("fictional-key");
        Assert.ThrowsExactly<InvalidOperationException>(()=>reader.AddWahaSender("fictional-key"));
        Assert.ThrowsExactly<InvalidOperationException>(()=>reader.AddWahaRetainedTargetHistory("fictional-key"));
        var sender=new ServiceCollection().AddWahaReceiptSender("fictional-key");
        Assert.ThrowsExactly<InvalidOperationException>(()=>sender.AddWahaRetainedReaderHistory("fictional-key"));
        sender.AddWahaRetainedTargetHistory("fictional-key");
    }
    [TestMethod]
    public async Task InboundNormalizesSameOpaqueIdentityAndNeverDowngradesMediaOrViewOnce()
    {
        using var wire=new Wire{Rows=JsonSerializer.Serialize(new[]{Row(),Row("m2",media:true,message:new{imageMessage=new{caption="fiction"}}),
            Row("m3",view:true),Row("m4",group:"999@g.us"),Row("m5",message:new{conversation="different"}),Row("m6",outbound:true)})};
        await using var host=Host(wire);var reader=host.GetRequiredService<IWahaRetainedReaderHistory>();
        var p=await reader.ReadInboundAsync(Group,Account,Start,End,0,25);
        Assert.AreEqual("false_100-10@g.us_m1_901@lid",p.Entries[0].ProviderMessageId);
        // Compare to actual live parser using the same unmodified provider payload.
        var original=JsonDocument.Parse(wire.Rows).RootElement[0];
        using var liveServices=new ServiceCollection().AddWahaReader("fictional-key").BuildServiceProvider();
        var live=liveServices.GetRequiredService<IWahaReader>().ReadMessage(JsonSerializer.SerializeToUtf8Bytes(new{eventName="unused"}),Group);
        Assert.IsNull(live);
        var envelope=new Dictionary<string,object>{{"event","message"},{"session","default"},{"payload",original}};
        live=liveServices.GetRequiredService<IWahaReader>().ReadMessage(JsonSerializer.SerializeToUtf8Bytes(envelope),Group);
        Assert.AreEqual(live!.MessageId,p.Entries[0].ProviderMessageId);Assert.AreEqual(live.Timestamp,p.Entries[0].Timestamp);
        CollectionAssert.AreEqual(new[]{WahaRetainedKind.Text,WahaRetainedKind.MediaUnavailable,WahaRetainedKind.Unsupported,
            WahaRetainedKind.Unverified,WahaRetainedKind.Unverified,WahaRetainedKind.Unverified},p.Entries.Select(e=>e.Kind).ToArray());
        Assert.IsTrue(p.Entries.Skip(1).All(e=>e.Text==null));
        StringAssert.Contains(wire.Calls.Single(c=>c.Contains("/chats/")),"filter.fromMe=false");
        Assert.AreEqual(2,wire.IdentityReads);Assert.AreEqual(1,wire.Reads);
    }
    [TestMethod]
    public async Task ChangedAccountAndBoundsRejectBeforeAnyFurtherScope()
    {
        using var wire=new Wire{ChangedIdentity=true};await using var host=Host(wire);
        var r=host.GetRequiredService<IWahaRetainedReaderHistory>();
        await Assert.ThrowsExactlyAsync<ArgumentException>(()=>r.ReadInboundAsync(Group,Account,Start,End,0,51));
        Assert.AreEqual(0,wire.Calls.Count);
        await Assert.ThrowsExactlyAsync<WahaException>(()=>r.ReadInboundAsync(Group,Account,Start,End,0,25));
        Assert.AreEqual(1,wire.Reads);
    }
    [TestMethod]
    public async Task OutboundMatchesOnlyPreviouslyKnownRawReceiptDigestAndExactGroupDirectionTime()
    {
        using var wire=new Wire{Rows=JsonSerializer.Serialize(new[]{Row("same",outbound:true),Row("different",outbound:true),
            Row("same",outbound:false),Row("same",outbound:true,group:"999@g.us"),Row("same",outbound:true,time:200)})};
        await using var host=Host(wire,true);var r=host.GetRequiredService<IWahaRetainedTargetHistory>();
        static string Receipt(string message)=>Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[]{"NOWEB-v1",Group,message})));
        var found=await r.ReadKnownOutboundAsync(Group,Account,Receipt("same"),Start,End,50);
        Assert.IsTrue(found.ExactIdentityFound);Assert.AreEqual(5,found.InspectedEntries);
        var absent=await r.ReadKnownOutboundAsync(Group,Account,Receipt("not-returned"),Start,End,50);
        Assert.IsFalse(absent.ExactIdentityFound);
        StringAssert.Contains(wire.Calls.First(c=>c.Contains("/chats/")),"filter.fromMe=true");
    }
}
