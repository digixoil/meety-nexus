namespace Meety.Nexus.Server.Storage;

/// <summary>The only row of its table: which running server may change this database.</summary>
public sealed class Instance
{
    public const short OnlyId = 1;

    public short Id { get; init; } = OnlyId;

    /// <summary>Random per start of a server.</summary>
    public required Guid Owner { get; set; }

    /// <summary>When this owner took over.</summary>
    public required DateTimeOffset Since { get; set; }
}
