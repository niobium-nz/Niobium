using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Niobium.WhatsApp.Waha
{
    internal sealed partial class WahaGroupAdmin(HttpClient client, string key) : IWahaGroupAdmin
    {
        // Hide the shared session implementation completely: even an interface
        // cast cannot access lifecycle or QR methods through this admin object.
        private sealed class Transport(HttpClient client, string key) : WahaSession(client, key)
        {
            internal Task<(HttpStatusCode Status, JsonElement Data)> JsonAsync(HttpMethod method, string path,
                HttpContent? content, CancellationToken token) => GroupJsonAsync(method, path, content, token);
        }

        private readonly Transport transport = new(client, key);
        public Task VerifyRuntimeAsync(CancellationToken token) => transport.VerifyRuntimeAsync(token);
        public Task<WahaSessionState> GetStatusAsync(CancellationToken token) => transport.GetStatusAsync(token);

        private const int MaximumMutationParticipants = 20;
        private const int MaximumInventoryParticipants = 1024;

        [GeneratedRegex(@"\A[0-9]{1,32}@(lid|c\.us|s\.whatsapp\.net)\z")]
        private static partial Regex ParticipantAddress();

        private static string RequireParticipant(string? id)
        {
            if (id == null || !ParticipantAddress().IsMatch(id))
                throw new ArgumentException("Expected an opaque participant address from the selected provider.");
            return id;
        }

        // NOWEB's toCusFormat explicitly maps the raw phone-JID suffix to c.us.
        // This equivalence only compares an exact same prefix and these two suffixes;
        // no phone/LID inference or replacement of the provider-returned ID.
        private static string MatchId(string id) => id.EndsWith("@s.whatsapp.net", StringComparison.Ordinal)
            ? id[..^"@s.whatsapp.net".Length] + "@c.us" : id;

        private static string Path(string group, string operation)
        {
            WahaMessage.ValidateGroup(group);
            return "default/groups/" + Uri.EscapeDataString(group) + "/participants/" + operation;
        }

        private async Task<JsonElement[]> ReadAsync(string group, string operation, CancellationToken token)
        {
            var (status, data) = await transport.JsonAsync(HttpMethod.Get, Path(group, operation), null, token);
            if (status != HttpStatusCode.OK)
                throw new WahaGroupAccessException((int)status);
            return Array(data);
        }

        private static JsonElement[] Array(JsonElement data)
        {
            if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > MaximumInventoryParticipants)
                throw new WahaException();
            return data.EnumerateArray().ToArray();
        }

        private static string Identity(JsonElement row, string name)
        {
            string? id = row.Text(name);
            if (id == null || !ParticipantAddress().IsMatch(id))
                throw new WahaException();
            return id;
        }

        private static string? OptionalParticipant(JsonElement row, string name, bool phoneOnly = false)
        {
            JsonElement field = row.Field(name);
            if (field.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
                return null;
            string id = Identity(row, name);
            if (phoneOnly && !MatchId(id).EndsWith("@c.us", StringComparison.Ordinal))
                throw new WahaException();
            return id;
        }

        public async Task<IReadOnlyList<WahaGroupParticipant>> ReadParticipantsAsync(string group, CancellationToken token)
        {
            List<WahaGroupParticipant> result = [];
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (JsonElement row in await ReadAsync(group, "v2", token))
            {
                string id = Identity(row, "id");
                if (!seen.Add(MatchId(id)))
                    throw new WahaException();
                WahaParticipantRole role = row.Text("role") switch
                {
                    "left" => WahaParticipantRole.Left,
                    "participant" => WahaParticipantRole.Participant,
                    "admin" => WahaParticipantRole.Admin,
                    "superadmin" => WahaParticipantRole.SuperAdmin,
                    _ => throw new WahaException()
                };
                result.Add(new(id, OptionalParticipant(row, "pn", true), role));
            }
            return result.AsReadOnly();
        }

        public async Task<IReadOnlyList<WahaGroupJoinRequest>> ReadJoinRequestsAsync(string group, CancellationToken token)
        {
            List<WahaGroupJoinRequest> result = [];
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (JsonElement row in await ReadAsync(group, "join-requests", token))
            {
                string id = Identity(row, "requesterId");
                if (!seen.Add(MatchId(id)))
                    throw new WahaException();
                JsonElement parent = row.Field("parentGroupId");
                string? parentId = null;
                if (parent.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                {
                    parentId = row.Text("parentGroupId");
                    try { WahaMessage.ValidateGroup(parentId!); } catch (ArgumentException) { throw new WahaException(); }
                }
                JsonElement method = row.Field("requestMethod");
                string? requestMethod = row.Text("requestMethod");
                if (method.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                    && requestMethod is not ("invite_link" or "linked_group_join" or "non_admin_add"))
                    throw new WahaException();
                JsonElement time = row.Field("timestamp");
                if (time.ValueKind != JsonValueKind.Number || !time.TryGetInt64(out long timestamp)
                    || timestamp < 0 || timestamp > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                    throw new WahaException();
                result.Add(new(id, OptionalParticipant(row, "requesterPn", true), OptionalParticipant(row, "addedById"),
                    parentId, requestMethod, timestamp == 0 ? null : timestamp));
            }
            return result.AsReadOnly();
        }

        public Task<IReadOnlyList<WahaParticipantOutcome>> ApproveJoinRequestsAsync(string group,
            IReadOnlyList<string> participantIds, CancellationToken token)
            => MutateAsync(group, participantIds, true, token);

        public Task<IReadOnlyList<WahaParticipantOutcome>> RemoveParticipantsAsync(string group,
            IReadOnlyList<string> participantIds, CancellationToken token)
            => MutateAsync(group, participantIds, false, token);

        private async Task<IReadOnlyList<WahaParticipantOutcome>> MutateAsync(string group,
            IReadOnlyList<string> participantIds, bool approve, CancellationToken token)
        {
            string path = Path(group, approve ? "join-requests/approve" : "remove");
            ArgumentNullException.ThrowIfNull(participantIds);
            if (participantIds.Count is < 1 or > MaximumMutationParticipants)
                throw new ArgumentException("Invalid participant batch size.", nameof(participantIds));
            string[] requested = participantIds.Select(RequireParticipant).ToArray();
            string[] keys = requested.Select(MatchId).ToArray();
            if (keys.Distinct(StringComparer.Ordinal).Count() != requested.Length)
                throw new ArgumentException("Duplicate participant identity.", nameof(participantIds));

            WahaParticipantOutcome[] Unknown(int? status = null, bool denied = false)
                => requested.Select(id => new WahaParticipantOutcome(id, null,
                    denied ? WahaParticipantDecision.Denied : WahaParticipantDecision.Unknown, status)).ToArray();

            token.ThrowIfCancellationRequested();
            HttpStatusCode status;
            JsonElement data;
            try
            {
                (status, data) = await transport.JsonAsync(HttpMethod.Post, path,
                    JsonContent.Create(new { participants = requested.Select(id => new { id }).ToArray() }), token);
            }
            catch (WahaException)
            {
                // Possible committed operation; no retry and no success inference.
                return Unknown();
            }

            if (status != HttpStatusCode.OK)
                return Unknown((int)status, status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);

            JsonElement[] rows;
            try { rows = Array(data); } catch (WahaException) { return Unknown(); }
            if (rows.Length > MaximumMutationParticipants)
                return Unknown();

            // Keep response order independent from the request. An unexpected
            // identity invalidates the whole evidence; duplicates only invalidate
            // the matching target. Missing entries remain unknown.
            Dictionary<string, List<JsonElement>> matched = new(StringComparer.Ordinal);
            foreach (JsonElement row in rows)
            {
                string id;
                try { id = Identity(row, approve ? "requesterId" : "jid"); }
                catch (WahaException) { return Unknown(); }
                string matcher = MatchId(id);
                if (!keys.Contains(matcher, StringComparer.Ordinal))
                    return Unknown();
                if (!matched.TryGetValue(matcher, out var list))
                    matched[matcher] = list = [];
                list.Add(row);
            }

            WahaParticipantOutcome[] result = Unknown();
            for (int i = 0; i < keys.Length; i++)
            {
                if (!matched.TryGetValue(keys[i], out var list) || list.Count != 1)
                    continue;
                JsonElement row = list[0];
                string providerId = Identity(row, approve ? "requesterId" : "jid");
                int? code;
                WahaParticipantDecision decision;
                if (approve)
                {
                    JsonElement success = row.Field("success");
                    JsonElement error = row.Field("error");
                    code = error.ValueKind == JsonValueKind.Number && error.TryGetInt32(out int number) ? number : null;
                    decision = success.ValueKind == JsonValueKind.True && error.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                        ? WahaParticipantDecision.Accepted
                        : success.ValueKind == JsonValueKind.False && code is >= 400 and < 500
                            ? WahaParticipantDecision.Denied : WahaParticipantDecision.Unknown;
                    if (decision == WahaParticipantDecision.Accepted)
                        code = 200;
                }
                else
                {
                    string? raw = row.Text("status");
                    code = int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : null;
                    decision = raw == "200" ? WahaParticipantDecision.Accepted
                        : code is >= 400 and < 500 ? WahaParticipantDecision.Denied : WahaParticipantDecision.Unknown;
                }
                result[i] = new(requested[i], providerId, decision, code);
            }
            return System.Array.AsReadOnly(result);
        }
    }
}
