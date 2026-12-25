using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Niobium.WhatsApp.Waha;

internal sealed class WahaExistingLinkInvitation(HttpClient client,string apiKey,string slot):IWahaExistingLinkInvitation
{
    private sealed record Details(WahaInvitationObservation Observation,string? Code=null,string? Address=null)
    { public override string ToString()=>nameof(Details); }
    private sealed record Account(string Id,string? Lid);
    private const int MaxJson=256*1024;
    private const string Prefix="You are invited to join this WhatsApp group if you wish: https://chat.whatsapp.com/";
    private static WahaInvitationResult Refused()=>new(WahaInvitationOutcome.RefusedBeforeSubmit,null);
    private static string Hash(string value)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string Normalize(string value)=>value.EndsWith("@s.whatsapp.net",StringComparison.Ordinal)
        ?value[..^"@s.whatsapp.net".Length]+"@c.us":value;
    private static bool Address(string? value)=>value!=null&&Regex.IsMatch(value,@"\A[0-9]{1,32}@(c\.us|s\.whatsapp\.net|lid)\z");
    private static bool Phone(string? value)=>Address(value)&&Normalize(value!).EndsWith("@c.us",StringComparison.Ordinal);
    private static bool Lid(string? value)=>Address(value)&&value!.EndsWith("@lid",StringComparison.Ordinal);
    private static bool Digest(string? value)=>value is {Length:64}&&value.All(char.IsAsciiHexDigitLower);
    private void Validate(WahaExistingLinkRequest r)
    {
        WahaMessage.ValidateGroup(r.Group);
        if(!Digest(r.AccountFingerprint)||!Digest(r.ExistingLinkDigest)
            ||r.MobileNumber==null||!Regex.IsMatch(r.MobileNumber,@"\A\+[1-9][0-9]{6,14}\z")
            ||!Regex.IsMatch(slot,@"\Aim-[a-f0-9]{32}\z")
            ||client.BaseAddress is not {} address||address.Scheme!="http"||address.Host!="127.0.0.1"||address.AbsolutePath!="/api/")
            throw new ArgumentException("Invalid exact existing-link invitation scope.");
    }
    private async Task<(HttpStatusCode Status,string Type,byte[] Bytes)> ReadAsync(string path,HttpMethod method,HttpContent? content,
        int limit,CancellationToken token)
    {
        using var request=new HttpRequestMessage(method,path){Content=content};
        request.Headers.Add("X-Api-Key",apiKey);
        request.Headers.Add("Accept","application/json, text/plain, text/html");
        request.Headers.ExpectContinue=false;
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
        if(response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created))
            return(response.StatusCode,"",[]);
        await response.Content.LoadIntoBufferAsync(limit,token);
        return(response.StatusCode,response.Content.Headers.ContentType?.MediaType??"",await response.Content.ReadAsByteArrayAsync(token));
    }
    private async Task<JsonElement> JsonAsync(string path,CancellationToken token)
    {
        var (status,type,bytes)=await ReadAsync(path,HttpMethod.Get,null,MaxJson,token);
        if(status!=HttpStatusCode.OK||type!="application/json")throw new InvalidDataException("Invitation provider read unavailable.");
        using var json=JsonDocument.Parse(bytes);return json.RootElement.Clone();
    }
    private static JsonElement Field(JsonElement value,string name)=>value.ValueKind==JsonValueKind.Object&&value.TryGetProperty(name,out var field)?field:default;
    private static string? Text(JsonElement value,string name)=>Field(value,name).ValueKind==JsonValueKind.String?Field(value,name).GetString():null;
    private async Task<Account?> AccountAsync(string fingerprint,CancellationToken token)
    {
        var version=await JsonAsync("server/version",token);
        if(Text(version,"version")!="2026.11.1"||Text(version,"engine")!="NOWEB")return null;
        var status=await JsonAsync("sessions/"+slot,token);
        var config=Field(status,"config");var store=Field(Field(config,"noweb"),"store");var hooks=Field(config,"webhooks");
        if(Text(status,"name")!=slot||Text(status,"status")!="WORKING"||Field(store,"enabled").ValueKind!=JsonValueKind.False
            ||!(hooks.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined||hooks.ValueKind==JsonValueKind.Array&&hooks.GetArrayLength()==0))return null;
        var me=await JsonAsync("sessions/"+slot+"/me",token);
        string? id=Text(me,"id"),lid=Text(me,"lid");
        if(!Address(id)||Hash(Normalize(id!))!=fingerprint
            ||Field(me,"lid").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.String)
            ||lid!=null&&!Lid(lid))return null;
        return new(Normalize(id!),lid);
    }
    private async Task<string?> CodeAsync(string group,CancellationToken token)
    {
        // Nest's pinned controller returns Promise<string>, not an arbitrary
        // URL. Accept JSON string or a bounded plain string body, including
        // Express's text/html string representation; never follow links.
        var (status,type,bytes)=await ReadAsync(slot+"/groups/"+Uri.EscapeDataString(group)+"/invite-code",HttpMethod.Get,null,1024,token);
        if(status!=HttpStatusCode.OK)return null;
        string? code;
        if(type=="application/json")
        {
            using var json=JsonDocument.Parse(bytes);
            code=json.RootElement.ValueKind==JsonValueKind.String?json.RootElement.GetString():null;
        }
        else code=type is "text/plain" or "text/html"?Encoding.UTF8.GetString(bytes):null;
        return code!=null&&Regex.IsMatch(code,@"\A[A-Za-z0-9_-]{10,64}\z")?code:null;
    }
    private static WahaInvitationEligibility Membership(JsonElement rows,Account owner,string recipient)
    {
        if(rows.ValueKind!=JsonValueKind.Array||rows.GetArrayLength() is <1 or >1024)return WahaInvitationEligibility.UncertainContact;
        var ids=new HashSet<string>(StringComparer.Ordinal);var phones=new HashSet<string>(StringComparer.Ordinal);
        int ownerMatches=0;bool admin=false,member=false,unmapped=false;
        foreach(var row in rows.EnumerateArray())
        {
            string? id=Text(row,"id"),pn=Text(row,"pn"),role=Text(row,"role");
            if(!Address(id)||role is not ("participant" or "admin" or "superadmin")
                ||Field(row,"pn").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String)
                ||pn!=null&&!Phone(pn))return WahaInvitationEligibility.UncertainContact;
            string primary=Normalize(id!);string? phone=pn==null?(Phone(primary)?primary:null):Normalize(pn);
            if(phone==null&&primary==owner.Lid&&Phone(owner.Id))phone=owner.Id; // Actual same-account /me mapping.
            if(Phone(primary)&&phone!=primary||!ids.Add(primary)||phone!=null&&!phones.Add(phone))
                return WahaInvitationEligibility.UncertainContact;
            // Store-disabled LID map has no independent lookup. With an
            // unresolved group LID, absence of recipient phone is not proven.
            if(phone==null)unmapped=true;
            if(primary==owner.Id||primary==owner.Lid||phone==owner.Id)
            {
                ownerMatches++;admin=role is "admin" or "superadmin";
                if(owner.Lid==primary&&Phone(owner.Id)&&phone!=null&&phone!=owner.Id)
                    return WahaInvitationEligibility.PermissionDenied;
            }
            if(phone==recipient||primary==recipient)member=true;
        }
        if(ownerMatches!=1||!admin)return WahaInvitationEligibility.PermissionDenied;
        if(member)return WahaInvitationEligibility.AlreadyMember;
        return unmapped?WahaInvitationEligibility.UncertainContact:WahaInvitationEligibility.Eligible;
    }
    private async Task<Details> InspectAsync(WahaExistingLinkRequest request,CancellationToken token)
    {
        Details Result(WahaInvitationEligibility value,bool identity=false,bool link=false,string? code=null,string? contact=null)
            =>new(new(value,identity,link),code,contact);
        string recipient=request.MobileNumber[1..]+"@c.us";
        var account=await AccountAsync(request.AccountFingerprint,token);
        if(account==null)return Result(WahaInvitationEligibility.PermissionDenied);
        var rows=await JsonAsync(slot+"/groups/"+Uri.EscapeDataString(request.Group)+"/participants/v2",token);
        var membership=Membership(rows,account,recipient);
        if(membership is WahaInvitationEligibility.PermissionDenied or WahaInvitationEligibility.UncertainContact)
            return Result(membership,true);
        var code=await CodeAsync(request.Group,token);
        if(code==null||Hash("https://chat.whatsapp.com/"+code)!=request.ExistingLinkDigest)
            return Result(WahaInvitationEligibility.PermissionDenied,true);
        var number=await JsonAsync("contacts/check-exists?phone="+Uri.EscapeDataString(request.MobileNumber[1..])+
            "&session="+slot,token);
        var known=Field(number,"numberExists");string? chat=Text(number,"chatId");
        // NOWEB checkNumberStatus returns the actual onWhatsApp JID, but no PN
        // when only a LID is returned. Never synthesize/recover a PN from LID.
        WahaInvitationEligibility state;
        if(known.ValueKind==JsonValueKind.False&&Field(number,"chatId").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            state=WahaInvitationEligibility.InvalidContact;
        else if(known.ValueKind!=JsonValueKind.True||!Phone(chat)||Normalize(chat!)!=recipient
            ||Field(number,"pn").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.String)
            ||Text(number,"pn") is {} pn&&(!Phone(pn)||Normalize(pn)!=recipient))
            state=WahaInvitationEligibility.UncertainContact;
        else state=membership;
        if(await AccountAsync(request.AccountFingerprint,token)!=account)return Result(WahaInvitationEligibility.PermissionDenied);
        return state==WahaInvitationEligibility.Eligible?Result(state,true,true,code,recipient):Result(state,true,true);
    }
    public async Task<WahaInvitationObservation> ObserveAsync(WahaExistingLinkRequest request,CancellationToken token=default)
    {
        Validate(request);
        try{return (await InspectAsync(request,token)).Observation;}
        catch(Exception) when(!token.IsCancellationRequested){return new(WahaInvitationEligibility.Unavailable,false,false);}
    }
    public async Task<WahaInvitationResult> SubmitOnceAsync(WahaExistingLinkRequest request,
        Func<CancellationToken,Task<bool>> stillAuthorized,CancellationToken token=default)
    {
        Validate(request);
        bool invoked=false;
        try
        {
            var preflight=await InspectAsync(request,token);
            if(preflight.Observation.Eligibility!=WahaInvitationEligibility.Eligible||preflight.Code==null||preflight.Address==null)
                return Refused();
            if(!await stillAuthorized(token))return Refused();
            token.ThrowIfCancellationRequested();
            // No raw recipient, group invite link or copy is accepted from the
            // caller as a send argument. Both derived from reverified scope.
            invoked=true;
            var (status,type,bytes)=await ReadAsync("sendText",HttpMethod.Post,JsonContent.Create(new
            {
                session=slot,chatId=preflight.Address,text=Prefix+preflight.Code,linkPreview=false
            }),MaxJson,token);
            if(status is not (HttpStatusCode.OK or HttpStatusCode.Created)||type!="application/json")
                return new(WahaInvitationOutcome.Unknown,null);
            using var json=JsonDocument.Parse(bytes);
            var key=Field(json.RootElement,"key");string? id=Text(key,"id"),to=Text(key,"remoteJid");
            if(id==null||!Regex.IsMatch(id,@"\A[A-Za-z0-9_-]{1,180}\z")||!Phone(to)||Normalize(to!)!=preflight.Address
                ||Field(key,"fromMe").ValueKind!=JsonValueKind.True)
                return new(WahaInvitationOutcome.Unknown,null);
            return new(WahaInvitationOutcome.Accepted,Convert.ToHexStringLower(SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(new[]{"NOWEB-existing-link-invite-v1",id}))));
        }
        catch(Exception){return invoked?new(WahaInvitationOutcome.Unknown,null):Refused();}
    }
}
