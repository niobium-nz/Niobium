using Niobium.Identity;

namespace Niobium.Platform.Identity;

internal enum RoleProvisioningReceiptState
{
    Pending = 0,
    Applied = 1,
    NoChange = 2,
    Conflict = 3,
}

/// <summary>
/// Private intent and receipt. One create-only operation ID per application; finalization is
/// conditional. Actor/subject details belong to the authority's private storage, not logs.
/// </summary>
internal sealed class RoleProvisioningOperation : ITrackable
{
    [EntityKey(EntityKeyKind.PartitionKey)]
    public Guid Application { get; set; }
    [EntityKey(EntityKeyKind.RowKey)]
    public Guid OperationId { get; set; }
    [EntityKey(EntityKeyKind.ETag)]
    public string? ETag { get; set; }
    [EntityKey(EntityKeyKind.Timestamp)]
    public DateTimeOffset? Timestamp { get; set; }
    public DateTimeOffset? Created { get; set; }
    public Guid Actor { get; set; }
    public Guid Subject { get; set; }
    public string Role { get; set; } = "";
    public int ActionCode { get; set; }
    public string? ExpectedVersion { get; set; }
    // Stored values are private stable integers, independent of public enum ordinal changes.
    public int ReceiptCode { get; set; }

    // Internal typed business accessors do not participate in the public storage mapping.
    internal EntitlementProvisioningAction Action
    {
        get => (EntitlementProvisioningAction)ActionCode;
        set => ActionCode = (int)value;
    }
    internal RoleProvisioningReceiptState ReceiptState
    {
        get => (RoleProvisioningReceiptState)ReceiptCode;
        set => ReceiptCode = (int)value;
    }
    public string? ResultVersion { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public Guid? ReconciledBy { get; set; }
    public DateTimeOffset? ReconciledAt { get; set; }

    // Guid's canonical D representation is the existing EntityKey mapper format.
    // Consumers request the model's identity; they must not encode its keys themselves.
    internal static string BuildPartitionKey(Guid application) => application.ToString("D");
    internal static string BuildRowKey(Guid operationId) => operationId.ToString("D");
}
