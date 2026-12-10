namespace Meety.Nexus.Server.Storage;

public enum ChangeRefusal
{
    /// <summary>This server does not own the database at the moment.</summary>
    NotOwner,

    /// <summary>Others hold the needed locks for too long.</summary>
    Busy,

    /// <summary>The database does not answer.</summary>
    DatabaseUnavailable,
}

/// <summary>Nothing was changed. Trying again later is safe.</summary>
public sealed class ChangeRefusedException(ChangeRefusal refusal, Exception? cause = null)
    : Exception($"The change was refused: {refusal}.", cause)
{
    public ChangeRefusal Refusal { get; } = refusal;
}

/// <summary>The connection broke during the commit and the database could not be asked afterwards:
/// nobody knows whether the change was saved.</summary>
public sealed class ChangeUncertainException(Exception cause)
    : Exception("It is not known whether the change was saved.", cause);
