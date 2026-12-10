using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Meety.Nexus.Server.Storage;

public sealed partial class NexusDbContext(DbContextOptions<NexusDbContext> options) : DbContext(options)
{
    public DbSet<Instance> Instances => Set<Instance>();

    public DbSet<User> Users => Set<User>();

    public DbSet<Device> Devices => Set<Device>();

    public DbSet<EnrolmentCode> Codes => Set<EnrolmentCode>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<Instance>(instance =>
        {
            instance.ToTable("instance", table => table.HasCheckConstraint("ck_instance_one_row", "id = 1"));
            instance.Property(row => row.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<User>(user =>
        {
            user.ToTable("users");
            user.Property(row => row.Id).ValueGeneratedNever();
            user.Property(row => row.LoginName).HasMaxLength(User.MaxNameLength);
            user.Property(row => row.LoginKey).HasMaxLength(User.MaxNameLength);
            user.Property(row => row.DisplayName).HasMaxLength(User.MaxNameLength);
            user.HasIndex(row => row.LoginKey).IsUnique();
        });

        modelBuilder.Entity<Device>(device =>
        {
            device.ToTable("devices");
            device.Property(row => row.Id).ValueGeneratedNever();
            device.Property(row => row.Name).HasMaxLength(Device.MaxNameLength);
            device.HasIndex(row => row.TokenHash).IsUnique();
            device.HasOne<User>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EnrolmentCode>(code =>
        {
            code.ToTable("codes");
            code.HasKey(row => row.UserId);
            code.Property(row => row.UserId).ValueGeneratedNever();
            code.HasIndex(row => row.CodeHash).IsUnique();
            code.HasOne<User>().WithOne().HasForeignKey<EnrolmentCode>(row => row.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        // PostgreSQL folds unquoted names to lower case; snake_case keeps queries by hand readable.
        foreach (IMutableEntityType entity in modelBuilder.Model.GetEntityTypes())
        {
            foreach (IMutableProperty property in entity.GetProperties())
            {
                property.SetColumnName(SnakeCase(property.Name));
            }
        }
    }

    private static string SnakeCase(string name) => WordStart().Replace(name, "_").ToLowerInvariant();

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])")]
    private static partial Regex WordStart();
}
