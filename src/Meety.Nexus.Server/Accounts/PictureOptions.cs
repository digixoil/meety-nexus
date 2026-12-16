namespace Meety.Nexus.Server.Accounts;

/// <summary>Settings under <c>Nexus:Pictures</c>.</summary>
public sealed class PictureOptions
{
    public const string SectionName = "Nexus:Pictures";

    /// <summary>Users can take over their picture from gravatar.com. It then learns that this server asks for the hash of
    /// their address. So it is a decision of the operator.</summary>
    public bool Gravatar { get; set; }
}
