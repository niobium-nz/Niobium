namespace Niobium.Identity
{
    public class LoginResult
    {
        public bool IsSuccess { get; set; }

        public string? OAuthError { get; set; }

        public AuthenticationKind? Challenge { get; set; }

        public string? ChallengeSubject { get; set; }
    }
}
