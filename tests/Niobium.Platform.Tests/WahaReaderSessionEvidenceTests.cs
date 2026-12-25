using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Niobium.WhatsApp.Waha;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class WahaReaderSessionEvidenceTests
{
    private static readonly string Fingerprint=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("900@c.us")));

    private sealed class Wire:DelegatingHandler
    {
        internal string Initial="WORKING", After="WORKING", FirstIdentity="900@s.whatsapp.net", LastIdentity="900@c.us";
        internal bool MissingIdentity;
        internal int States, Identities;
        internal List<string> Calls=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Assert.AreEqual(HttpMethod.Get,request.Method);
            Assert.AreEqual("127.0.0.1",request.RequestUri!.Host);
            Assert.AreEqual("fictional-reader-key",request.Headers.GetValues("X-Api-Key").Single());
            var path=request.RequestUri.PathAndQuery;
            Calls.Add(path);
            if(path=="/api/server/version") return Response("""{"version":"2026.11.1","engine":"NOWEB"}""");
            if(path=="/api/sessions/default")
                return Response("{\"name\":\"default\",\"status\":\""+(++States==1?Initial:After)+"\"}");
            Assert.AreEqual("/api/sessions/default/me",path);
            Identities++;
            return MissingIdentity?Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))
                :Response("{\"id\":\""+(Identities==1?FirstIdentity:LastIdentity)+"\"}");
        }
        private static Task<HttpResponseMessage> Response(string body)=>Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(body,null,"application/json")});
    }

    private static ServiceProvider Host(Wire wire)
    {
        var services=new ServiceCollection().AddWahaReader("fictional-reader-key");
        services.AddHttpClient(typeof(IWahaReader).FullName!).AddHttpMessageHandler(()=>wire);
        return services.BuildServiceProvider();
    }
    [TestMethod]
    [DataRow("WORKING",WahaSessionState.Working)]
    [DataRow("SCAN_QR_CODE",WahaSessionState.ScanQrCode)]
    public async Task OnlyMetadataAndExactNormalizedIdentityBeforeAndAfterState(string state,WahaSessionState expected)
    {
        using var wire=new Wire{Initial=state,After=state};await using var host=Host(wire);
        var client=host.GetRequiredService<IWahaReader>();
        Assert.IsInstanceOfType<IWahaReaderSessionEvidence>(client);
        var result=await ((IWahaReaderSessionEvidence)client).ObserveAccountAsync(Fingerprint);
        Assert.AreEqual(new WahaReaderSessionObservation(expected,true),result);
        Assert.AreEqual(2,wire.States);Assert.AreEqual(2,wire.Identities);Assert.AreEqual(5,wire.Calls.Count);
    }

    [TestMethod]
    public async Task MissingOrChangedAccountAndChangedStateRemainUnverified()
    {
        foreach(var wire in new[]{new Wire{Initial="SCAN_QR_CODE",After="SCAN_QR_CODE",MissingIdentity=true},
            new Wire{FirstIdentity="901@c.us"},new Wire{LastIdentity="901@lid"},new Wire{After="STOPPED"}})
        {
            using(wire)
            {
                await using var host=Host(wire);var client=(IWahaReaderSessionEvidence)host.GetRequiredService<IWahaReader>();
                var result=await client.ObserveAccountAsync(Fingerprint);
                Assert.AreEqual(new WahaReaderSessionObservation(WahaSessionState.Unavailable,false),result);
                Assert.IsTrue(wire.Identities<=2);
            }
        }
    }

    [TestMethod]
    public async Task InvalidFingerprintAndStoppedSessionDoNotReadIdentityOrMessages()
    {
        using var wire=new Wire{Initial="STOPPED"};await using var host=Host(wire);
        var client=(IWahaReaderSessionEvidence)host.GetRequiredService<IWahaReader>();
        await Assert.ThrowsExactlyAsync<ArgumentException>(()=>client.ObserveAccountAsync("not-a-fingerprint"));
        Assert.AreEqual(0,wire.Calls.Count);
        Assert.AreEqual(new WahaReaderSessionObservation(WahaSessionState.Stopped,false),await client.ObserveAccountAsync(Fingerprint));
        Assert.AreEqual(0,wire.Identities);Assert.AreEqual(2,wire.Calls.Count);
    }
}
