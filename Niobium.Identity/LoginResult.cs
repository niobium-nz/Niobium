namespace Niobium.Identity
{
    public class LoginResult
    {
        public bool IsSuccess { get; set; }

        /// <summary>A safe machine-readable authentication failure code, when available.</summary>
        public string? Error { get; set; }

        // Retain source/binary compatibility during coordinated consumer upgrades.
        // The alias is not another property in the serialized contract.
        [System.Text.Json.Serialization.JsonIgnore]
        public string? OAuthError { get => Error; set => Error = value; }

        public AuthenticationKind? Challenge { get; set; }

        public string? ChallengeSubject { get; set; }
    }
}
