using System.Net;

namespace Niobium.Channel.Identity
{
    public sealed record EmailChallengeResponse(HttpStatusCode StatusCode, Guid? ChallengeId)
    {
        public string? Error { get; init; }
    }
}
