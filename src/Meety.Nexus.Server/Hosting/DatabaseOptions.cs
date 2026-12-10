using Microsoft.Extensions.Options;
using Npgsql;

namespace Meety.Nexus.Server.Hosting;

/// <summary>Settings under <c>Nexus:Database</c>.</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Nexus:Database";

    /// <summary>Npgsql connection string. Contains the password, so it is never logged.</summary>
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>Update the tables at the start. Off: run <c>migrate</c> with an account that may do it.</summary>
    public bool MigrateAtStart { get; set; } = true;
}

/// <summary>Names the setting that is wrong, never its value.</summary>
public sealed class DatabaseOptionsValidator : IValidateOptions<DatabaseOptions>
{
    private const string Setting = DatabaseOptions.SectionName + ":" + nameof(DatabaseOptions.ConnectionString);

    public ValidateOptionsResult Validate(string? name, DatabaseOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            return ValidateOptionsResult.Fail($"{Setting} is missing.");
        }

        NpgsqlConnectionStringBuilder parsed;
        try
        {
            parsed = new NpgsqlConnectionStringBuilder(options.ConnectionString);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidCastException)
        {
            return ValidateOptionsResult.Fail($"{Setting} is not a PostgreSQL connection string.");
        }

        return string.IsNullOrWhiteSpace(parsed.Host) || string.IsNullOrWhiteSpace(parsed.Database)
            ? ValidateOptionsResult.Fail($"{Setting} needs Host and Database.")
            : ValidateOptionsResult.Success;
    }
}
