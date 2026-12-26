namespace Niobium.Database.StorageTable
{
    public class StorageTableOptions
    {
        public string? FullyQualifiedDomainName { get; set; }

        public string? Key { get; set; }

        /// <summary>
        /// Opt in to provider-neutral repository failures and single-attempt mutation requests.
        /// Legacy callers retain their existing exception and retry behavior by default.
        /// </summary>
        public bool ReportSemanticFailures { get; set; }

        public int MaxRetries { get; set; } = 5;

        public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(5);

        public TimeSpan? ConnectionIdleTimeout { get; set; }

        public bool EnableInteractiveIdentity { get; set; }
    }
}
