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

    [Fact]
    public void ConnectionStrings_TryKerberosOnlyIfTheOperatorWantsIt()
    {
        Assert.Equal(GssEncryptionMode.Disable, Pooled("Host=db;Database=nexus").GssEncryptionMode);
        Assert.Equal(GssEncryptionMode.Prefer, Pooled("Host=db;Database=nexus;GSS Encryption Mode=Prefer").GssEncryptionMode);
        Assert.Equal(GssEncryptionMode.Disable, new NpgsqlConnectionStringBuilder(StorageRegistration.OwnerConnectionString("Host=db;Database=nexus")).GssEncryptionMode);
    }

    [Theory]
    [InlineData(null, 8090)]
    [InlineData("http://*:9000", 9000)]
    [InlineData("http://127.0.0.1:9001;http://[::1]:9002", 9001)]
    public void HealthProbe_AsksThePortForClients(string? addresses, int port) => Assert.Equal(port, HealthProbe.Port(addresses));

    private static NpgsqlConnectionStringBuilder Pooled(string configured) => new(StorageRegistration.PooledConnectionString(configured));

    private static ValidateOptionsResult Validate(string connectionString) =>
        new DatabaseOptionsValidator().Validate(null, new DatabaseOptions { ConnectionString = connectionString });
}
