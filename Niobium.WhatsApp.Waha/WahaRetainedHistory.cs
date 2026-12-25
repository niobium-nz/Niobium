using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Niobium.WhatsApp.Waha
{
    // Read-only transport; lifecycle is not exposed through either history interface.
    internal sealed class WahaRetainedTransport(HttpClient client, string key) : WahaSession(client, key)
    {
        private const int MaximumOffset = 200;
        private const int MaximumLimit = 50;

        internal async Task<JsonElement[]> ReadAsync(string group,string fingerprint,DateTimeOffset from,
            DateTimeOffset through,int offset,int limit,bool outbound,CancellationToken token)
        {
            WahaMessage.ValidateGroup(group);
            RequireDigest(fingerprint);
            if (from.Offset != TimeSpan.Zero || through.Offset != TimeSpan.Zero || from == default
                || through <= from || through-from > TimeSpan.FromHours(24)
                || offset is < 0 or > MaximumOffset || limit is < 1 or > MaximumLimit
                || offset+limit > MaximumOffset)
                throw new ArgumentException("Invalid retained history bounds.");
            await VerifyRuntimeAsync(token);
            await RequireAccountAsync(fingerprint,token);
            // Provider inclusive second filters; the caller also applies the exact
            // half-open UTC window. No media downloads (including quoted media).
            var path="default/chats/"+Uri.EscapeDataString(group)+"/messages?limit="+limit.ToString(CultureInfo.InvariantCulture)
                +"&offset="+offset.ToString(CultureInfo.InvariantCulture)
                +"&filter.timestamp.gte="+from.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
                +"&filter.timestamp.lte="+through.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
                +"&filter.fromMe="+(outbound?"true":"false")+"&sortBy=timestamp&sortOrder="+(outbound?"desc":"asc")
                +"&merge=false&downloadMedia=false";
            var (status, data)=await GroupJsonAsync(HttpMethod.Get,path,null,token);
            if(status!=HttpStatusCode.OK || data.ValueKind!=JsonValueKind.Array || data.GetArrayLength()>limit)
                throw new WahaException();
            await RequireAccountAsync(fingerprint,token);
            return data.EnumerateArray().ToArray();
        }

        private async Task RequireAccountAsync(string fingerprint,CancellationToken token)
        {
            if(await GetStatusAsync(token)!=WahaSessionState.Working) throw new WahaException();
            var (status, me)=await GroupJsonAsync(HttpMethod.Get,"sessions/default/me",null,token);
            string? id=me.Text("id");
            if(status!=HttpStatusCode.OK || id==null || !Participant(id)
                || AccountFingerprint(id) != fingerprint)
                throw new WahaException();
        }
        internal static void RequireDigest(string digest)
        {
            if(digest is not {Length:64} || !digest.All(char.IsAsciiHexDigitLower))
                throw new ArgumentException("Expected verified account or operation fingerprint.");
        }
        internal static bool Participant(string value)=>Regex.IsMatch(value,@"\A[0-9]{1,32}@(lid|c\.us|s\.whatsapp\.net)\z");
        internal static string AccountFingerprint(string value)
        {
            if (!Participant(value)) throw new WahaException();
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(value))));
        }
        private static string Normalize(string value)=>value.EndsWith("@s.whatsapp.net",StringComparison.Ordinal)
            ? value[..^"@s.whatsapp.net".Length]+"@c.us" : value;

        internal static (string Id,string RawId,DateTimeOffset Time,JsonElement Message,JsonElement Key)? Identity(
            JsonElement row,string group,bool outbound)
        {
            var raw=row.Field("_data");var key=raw.Field("key");var time=row.Field("timestamp");
            string? id=key.Text("id"),serialized=row.Text("id"),participant=key.Text("participant");
            var fromMe=outbound?JsonValueKind.True:JsonValueKind.False;
            if(row.Text("from")!=group || key.Text("remoteJid")!=group || row.Field("fromMe").ValueKind!=fromMe
                ||key.Field("fromMe").ValueKind!=fromMe || id is not {Length:>0 and <=180}
                ||id.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c is not ('-' or '_'))
                ||(participant!=null&&!Participant(participant))
                ||key.Field("participant").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String)
                ||time.ValueKind!=JsonValueKind.Number || !time.TryGetInt64(out long seconds) || seconds is <1 or >253402300799)
                return null;
            string expected=(outbound?"true":"false")+"_"+group+"_"+id+(participant==null?"":"_"+Normalize(participant));
            if(serialized!=expected) return null;
            return (expected,id,DateTimeOffset.FromUnixTimeSeconds(seconds),raw.Field("message"),key);
        }

        internal static string ReceiptDigest(string group,string rawId)=>Convert.ToHexStringLower(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new[]{"NOWEB-v1",group,rawId})));
    }

    internal sealed class WahaRetainedReaderHistory(HttpClient client,string key) : IWahaRetainedReaderHistory
    {
        private readonly WahaRetainedTransport transport=new(client,key);
        public async Task<WahaRetainedPage> ReadInboundAsync(string group,string accountFingerprint,
            DateTimeOffset fromInclusive,DateTimeOffset throughExclusive,int offset,int limit,CancellationToken token)
        {
            var rows=await transport.ReadAsync(group,accountFingerprint,fromInclusive,throughExclusive,offset,limit,false,token);
            return new(offset,limit,Array.AsReadOnly(rows.Select(r=>Project(r,group)).ToArray()));
        }

        private static WahaRetainedEntry Project(JsonElement row,string group)
        {
            if(WahaRetainedTransport.Identity(row,group,false) is not {} identity)
                return new(null,null,null,WahaRetainedKind.Unverified);
            var message=identity.Message;
            WahaRetainedEntry Result(WahaRetainedKind kind,string? text=null)=>new(identity.Id,identity.Time,text,kind);
            if(row.Field("viewOnce").ValueKind==JsonValueKind.True || identity.Key.Field("isViewOnce").ValueKind==JsonValueKind.True
                ||row.Field("isGroupStatus").ValueKind==JsonValueKind.True
                ||message.Field("viewOnceMessage").ValueKind==JsonValueKind.Object
                ||message.Field("viewOnceMessageV2").ValueKind==JsonValueKind.Object
                ||message.Field("viewOnceMessageV2Extension").ValueKind==JsonValueKind.Object
                ||message.Field("ephemeralMessage").ValueKind==JsonValueKind.Object)
                return Result(WahaRetainedKind.Unsupported);
            if(row.Field("hasMedia").ValueKind==JsonValueKind.True || message.Field("imageMessage").ValueKind==JsonValueKind.Object)
                return Result(WahaRetainedKind.MediaUnavailable);
            if(row.Field("hasMedia").ValueKind!=JsonValueKind.False || row.Field("media").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                ||row.Field("isGroupStatus").ValueKind is not (JsonValueKind.False or JsonValueKind.Undefined))
                return Result(WahaRetainedKind.Unverified);
            string? raw=message.Text("conversation")??message.Field("extendedTextMessage").Text("text");
            string? text=row.Text("body");
            // Reuse the same serialized ID/timestamp/body fields as live
            // WahaReader, but require ordinary unwrapped text to avoid a
            // caption, poll, edit or unknown message becoming a new text post.
            if(raw==null || raw!=text || string.IsNullOrWhiteSpace(text)) return Result(WahaRetainedKind.Unverified);
            return Result(WahaRetainedKind.Text,text);
        }
    }

    internal sealed class WahaRetainedTargetHistory(HttpClient client,string key) : IWahaRetainedTargetHistory
    {
        private readonly WahaRetainedTransport transport=new(client,key);
        public async Task<WahaOutboundHistoryEvidence> ReadKnownOutboundAsync(string group,string accountFingerprint,
            string expectedProviderIdentitySha256,DateTimeOffset fromInclusive,DateTimeOffset throughExclusive,
            int limit,CancellationToken token)
        {
            WahaRetainedTransport.RequireDigest(expectedProviderIdentitySha256);
            var rows=await transport.ReadAsync(group,accountFingerprint,fromInclusive,throughExclusive,0,limit,true,token);
            int matches=0;
            foreach(var row in rows)
            {
                if(WahaRetainedTransport.Identity(row,group,true) is not {} id
                    ||id.Time<fromInclusive||id.Time>=throughExclusive
                    ||row.Field("isGroupStatus").ValueKind==JsonValueKind.True
                    ||id.Key.Field("isViewOnce").ValueKind==JsonValueKind.True)continue;
                if(WahaRetainedTransport.ReceiptDigest(group,id.RawId)==expectedProviderIdentitySha256) matches++;
            }
            return new(rows.Length,matches==1);
        }
    }
}
