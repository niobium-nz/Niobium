namespace Niobium.Profile
{
    public class ProfileOptions
    {
        public required string ProfileServiceHost { get; set; }

        public required string ProfileServiceEndpoint { get; set; } = Constants.DefaultProfileEndpoint;

        public string? ProfileAppID { get; set; }

        /// <summary>Optional workload identity explicitly selected by the host.</summary>
        public string? WorkloadIdentityClientId { get; set; }

        /// <summary>Whole authoritative operation deadline, including credential and response body.</summary>
        public TimeSpan AuthoritativeTimeout { get; set; } = TimeSpan.FromSeconds(30);

        public bool TestMode { get; set; }

        public void Validate()
        {
            ArgumentNullException.ThrowIfNull(ProfileServiceHost, nameof(ProfileServiceHost));
            ProfileServiceHost = ProfileServiceHost.Trim();
            if (ProfileServiceHost.EndsWith('/'))
            {
                ProfileServiceHost = ProfileServiceHost[..^1];
            }

            ArgumentNullException.ThrowIfNull(ProfileServiceEndpoint, nameof(ProfileServiceEndpoint));
            ProfileServiceEndpoint = ProfileServiceEndpoint.Trim();
            if (!ProfileServiceEndpoint.StartsWith('/'))
            {
                ProfileServiceEndpoint = $"/{ProfileServiceEndpoint}";
            }
        }
    }
}
