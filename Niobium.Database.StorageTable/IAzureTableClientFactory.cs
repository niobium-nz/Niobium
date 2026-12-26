using Azure.Data.Tables;

namespace Niobium.Database.StorageTable
{
    public interface IAzureTableClientFactory
    {
        /// <summary>Enable the explicitly opted-in neutral failure contract.</summary>
        bool ReportSemanticFailures => false;

        /// <summary>
        /// True only when mutation clients cannot replay a submitted request after an uncertain response.
        /// Custom factories must leave this false unless they can guarantee it.
        /// </summary>
        bool GuaranteesSingleAttemptWrites => false;

        Task<TableServiceClient> CreateClientAsync(IEnumerable<DatabasePermissions> permissions, string table, string? partition = null, CancellationToken cancellationToken = default);
    }
}
