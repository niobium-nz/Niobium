using System.Text.Json.Serialization;
using Niobium.Identity;

namespace Niobium.Channel.Identity
{
    internal sealed record EmailChallengeRequest([property: JsonPropertyName("email")] string Email);
    internal sealed record EmailChallengeBody([property: JsonPropertyName("challengeId")] Guid ChallengeId);

    // Explicit wire metadata stays available when the consuming Blazor WASM
    // application is trimmed. No reflection-based DTO discovery is needed.
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(EmailChallengeRequest))]
    [JsonSerializable(typeof(EmailChallengeBody))]
    [JsonSerializable(typeof(TokenExchangeError))]
    [JsonSerializable(typeof(TokenExchangeResponse))]
    [JsonSerializable(typeof(StorageSignature))]
    internal partial class IdentityClientJsonContext : JsonSerializerContext { }
}
