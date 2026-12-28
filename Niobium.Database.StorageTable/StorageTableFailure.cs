using Azure;

namespace Niobium.Database.StorageTable;

internal static class StorageTableFailure
{
    internal static RepositoryFailureException Read(Exception error)
        => new(Classify(error), RepositoryWriteOutcome.NotApplicable, error);

    internal static RepositoryFailureException PointRead(Exception error)
    {
        // Unlike a write or wider query, a point read must not report an
        // ambiguous resource/dependency absence as a missing business entity.
        RepositoryFailureKind kind = error is RequestFailedException { Status: 404, ErrorCode: "TableNotFound" }
            ? RepositoryFailureKind.Unavailable
            : Classify(error);
        return new(kind == RepositoryFailureKind.Missing ? RepositoryFailureKind.Unknown : kind,
            RepositoryWriteOutcome.NotApplicable, error);
    }

    internal static RepositoryFailureException Write(Exception error, bool previousWriteConfirmed,
        bool submitted, bool singleAttempt)
    {
        // An earlier successful batch, an ambiguous in-flight mutation, or an unknown retry history
        // all prevent a definitive statement about the entire requested write. Never inspect
        // individual inner errors of an aggregate or assume cancellation means no commit.
        bool definitiveRejection = singleAttempt && error is RequestFailedException
        {
            Status: 400 or 401 or 403 or 404 or 409 or 412 or 413 or 422
        };
        RepositoryWriteOutcome outcome = !previousWriteConfirmed && (!submitted || definitiveRejection)
            ? RepositoryWriteOutcome.NotCommitted : RepositoryWriteOutcome.PossiblyCommitted;
        return new(Classify(error), outcome, error);
    }

    private static RepositoryFailureKind Classify(Exception error)
    {
        if (error is OperationCanceledException)
            return RepositoryFailureKind.Cancelled;
        if (error is RequestFailedException native)
        {
            return native.Status switch
            {
                409 when String.Equals(native.ErrorCode, "EntityAlreadyExists", StringComparison.Ordinal) => RepositoryFailureKind.AlreadyExists,
                409 => RepositoryFailureKind.Conflict,
                412 => RepositoryFailureKind.StaleVersion,
                404 => RepositoryFailureKind.Missing,
                401 or 403 => RepositoryFailureKind.AccessDenied,
                400 or 413 or 422 => RepositoryFailureKind.Rejected,
                0 or 408 or 429 or >= 500 => RepositoryFailureKind.Unavailable,
                _ => RepositoryFailureKind.Unknown,
            };
        }
        if (error is ApplicationException application)
        {
            return application.ErrorCode switch
            {
                InternalError.AuthenticationRequired or InternalError.Forbidden => RepositoryFailureKind.AccessDenied,
                InternalError.BadRequest => RepositoryFailureKind.Rejected,
                InternalError.NotFound => RepositoryFailureKind.Missing,
                InternalError.ServiceUnavailable or InternalError.RequestTimeout => RepositoryFailureKind.Unavailable,
                _ => RepositoryFailureKind.Unknown,
            };
        }
        return error switch
        {
            HttpRequestException or IOException or TimeoutException => RepositoryFailureKind.Unavailable,
            ArgumentException or NotSupportedException => RepositoryFailureKind.Rejected,
            _ => RepositoryFailureKind.Unknown,
        };
    }
}
