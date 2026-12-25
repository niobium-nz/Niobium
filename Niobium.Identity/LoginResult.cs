using System.Net;

namespace Niobium.Identity
{
    public class LoginResult
    {
        public bool IsSuccess { get; set; }

        /// <summary>A safe machine-readable authentication failure code, when available.</summary>
        public string? Error { get; set; }

        /// <summary>Normalized channel authentication status when the outcome is known.
        /// Non-HTTP implementations or a failure after a later renewal can leave this null.</summary>
        public HttpStatusCode? StatusCode { get; set; }


        public AuthenticationKind? Challenge { get; set; }

        public string? ChallengeSubject { get; set; }
    }
}
