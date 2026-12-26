namespace Niobium;

/// <summary>Provider-independent failure of a repository operation.</summary>
public enum RepositoryFailureKind
{
    Unknown,
    AlreadyExists,
    Conflict,
    StaleVersion,
    Missing,
    Rejected,
    AccessDenied,
    Unavailable,
    Cancelled,
}

/// <summary>Evidence about the entire requested mutation, not only its last provider request.</summary>
public enum RepositoryWriteOutcome
{
    NotApplicable,
    NotCommitted,
    PossiblyCommitted,
}

/// <summary>
/// A repository adapter's classification, not permission to retry. PossiblyCommitted includes
/// confirmed partial success and ambiguous submission; reconcile before retrying or releasing a fence.
/// Provider-specific inner exceptions are for restricted diagnostics, not channel responses.
/// </summary>
public sealed class RepositoryFailureException : Exception
{
    public RepositoryFailureKind Kind { get; }
    public RepositoryWriteOutcome WriteOutcome { get; }

    public RepositoryFailureException(RepositoryFailureKind kind, RepositoryWriteOutcome writeOutcome,
        Exception? innerException = null)
        : base("The repository operation did not complete successfully.", innerException)
    {
        Kind = kind;
        WriteOutcome = writeOutcome;
    }
}
