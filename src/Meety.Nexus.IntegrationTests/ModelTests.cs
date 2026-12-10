using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.IntegrationTests;

public sealed class ModelTests
{
    [Fact]
    public void Model_HasAMigrationForEveryChange()
    {
        using NexusDbContext database = new(new DbContextOptionsBuilder<NexusDbContext>().UseNpgsql("Host=unused;Database=unused").Options);
        Assert.False(database.Database.HasPendingModelChanges(), "Add a migration: dotnet ef migrations add <Name>");
    }
}
