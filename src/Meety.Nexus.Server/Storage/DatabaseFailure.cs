using Npgsql;

namespace Meety.Nexus.Server.Storage;

internal enum DatabaseFailure
{
    /// <summary>Not a failure of the database, or one that repeating does not change.</summary>
    None,

    /// <summary>Two transactions were in each other's way; repeating helps.</summary>
    Conflict,

    /// <summary>Waited too long for a lock.</summary>
    LockTimeout,

    /// <summary>The connection broke, or the server is stopping or starting.</summary>
    ConnectionLost,

    /// <summary>No answer in time, or no free connection.</summary>
    Timeout,
}

internal static class DatabaseFailures
{
    public static DatabaseFailure Classify(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case PostgresException postgres:
                    return Classify(postgres.SqlState);
                case NpgsqlException { InnerException: TimeoutException }:
                    return DatabaseFailure.Timeout;
                case NpgsqlException:
                    return DatabaseFailure.ConnectionLost;
                default:
                    break; // EF Core wraps the cause in its own exceptions.
            }
        }

        return DatabaseFailure.None;
    }

    /// <summary>Whether a failed commit may have taken effect all the same. Only an ordinary
    /// error answer, such as a violated constraint, proves that it has not.</summary>
    public static bool LeavesCommitOpen(Exception exception) =>
        Classify(exception) is DatabaseFailure.ConnectionLost or DatabaseFailure.Timeout;

    private static DatabaseFailure Classify(string sqlState) => sqlState switch
    {
        PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure => DatabaseFailure.Conflict,
        PostgresErrorCodes.LockNotAvailable => DatabaseFailure.LockTimeout,
        PostgresErrorCodes.QueryCanceled => DatabaseFailure.Timeout,
        PostgresErrorCodes.TooManyConnections => DatabaseFailure.Timeout,
        "25P03" => DatabaseFailure.ConnectionLost, // idle in transaction for too long
        _ when sqlState.StartsWith("57P", StringComparison.Ordinal) || sqlState.StartsWith("08", StringComparison.Ordinal)
            => DatabaseFailure.ConnectionLost,
        _ => DatabaseFailure.None,
    };
}
