using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Meety.Nexus.Server.Storage;

/// <summary>Used by <c>dotnet ef</c> only; adding a migration needs no database.</summary>
internal sealed class DesignTimeContext : IDesignTimeDbContextFactory<NexusDbContext>
{
    public NexusDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<NexusDbContext>().UseNpgsql("Host=unused;Database=unused").Options);
}
