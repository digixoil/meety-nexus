using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Storage;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Meety.Nexus.UnitTests;

public sealed class DatabaseOptionsTests
{
    [Theory]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("Host=db")]
    [InlineData("Database=nexus")]
    [InlineData("Host=db;Database=nexus;Password=secret-value;Port=abc")]
    [InlineData("Host=db;Database=nexus;Password=secret-value;Unknown=1")]
    public void Validate_UnusableConnectionString_NamesSettingWithoutValue(string connectionString)
    {
        ValidateOptionsResult result = Validate(connectionString);

        Assert.True(result.Failed);
        Assert.Contains("Nexus:Database:ConnectionString", result.FailureMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-value", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_HostAndDatabase_IsEnough() => Assert.True(Validate("Host=db;Database=nexus").Succeeded);

    [Fact]
    public void PooledConnectionString_LimitsConnections_UnlessTheOperatorDid()
    {
        Assert.Equal(20, Pooled("Host=db;Database=nexus").MaxPoolSize);
        Assert.Equal(50, Pooled("Host=db;Database=nexus;Maximum Pool Size=50").MaxPoolSize);
        Assert.StartsWith("-c search_path=x ", Pooled("Host=db;Database=nexus;Options=-c search_path=x").Options, StringComparison.Ordinal);
    }

    private static NpgsqlConnectionStringBuilder Pooled(string configured) => new(StorageRegistration.PooledConnectionString(configured));

    private static ValidateOptionsResult Validate(string connectionString) =>
        new DatabaseOptionsValidator().Validate(null, new DatabaseOptions { ConnectionString = connectionString });
}
