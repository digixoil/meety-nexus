using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Meety.Nexus.Server.Administration;

/// <param name="Id">Never changes.</param>
/// <param name="Name">Unique.</param>
/// <param name="CreatedAt">When the account was made.</param>
/// <param name="Ready">Has a password.</param>
/// <param name="SetupExpiresAt">Of the unused setup link; <c>null</c> if there is none.</param>
public sealed record AdministratorInfo(Guid Id, string Name, DateTimeOffset CreatedAt, bool Ready, DateTimeOffset? SetupExpiresAt);

/// <summary>Who may administer. Only the command line on the server changes that, so a stolen session
/// cannot make itself a permanent entrance.</summary>
public sealed class Administrators(Changes changes, IDbContextFactory<NexusDbContext> contexts, TimeProvider time)
{
    private static readonly TimeSpan SetupTime = TimeSpan.FromMinutes(30);

    public async Task<IReadOnlyList<AdministratorInfo>> ListAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await database.Administrators.OrderBy(row => row.NameKey)
                .Select(row => new AdministratorInfo(row.Id, row.Name, row.CreatedAt, row.PasswordHash != null, row.SetupExpiresAt > now ? row.SetupExpiresAt : null))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <param name="name">Follows <see cref="Names.LoginKey"/>.</param>
    /// <param name="cancellationToken">See <see cref="Changes.RunAsync"/>.</param>
    /// <returns>The code for the setup, or <c>null</c> if the name is taken.</returns>
    public async Task<NewCode?> CreateAsync(string name, CancellationToken cancellationToken)
    {
        string key = Names.LoginKey(name) ?? throw new ArgumentException("Not a login name.", nameof(name));
        (string code, byte[] hash) = Secrets.NewCodeWithHash();
        Guid id = Guid.NewGuid();
        try
        {
            return await changes.RunAsync([], async change =>
            {
                DateTimeOffset expires = change.Now + SetupTime;
                change.Database.Administrators.Add(new Administrator
                {
                    Id = id,
                    Name = name,
                    NameKey = key,
                    CreatedAt = change.Now,
                    SetupCodeHash = hash,
                    SetupExpiresAt = expires,
                });
                await change.RecordAsync(Actor.CommandLine, AuditAction.CreateAdministrator, subject: id).ConfigureAwait(false);
                return new NewCode(code, expires);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return null;
        }
    }

    /// <summary>Takes away the password and ends all sessions.</summary>
    /// <returns>The code for a new setup, or <c>null</c> if there is no such administrator.</returns>
    public async Task<NewCode?> ResetAsync(Guid id, CancellationToken cancellationToken)
    {
        (string code, byte[] hash) = Secrets.NewCodeWithHash();
        return await changes.RunAsync([], async change =>
        {
            if (await change.LockAdministratorAsync(id).ConfigureAwait(false) is not { } administrator)
            {
                return null;
            }

            DateTimeOffset expires = change.Now + SetupTime;
            (administrator.PasswordHash, administrator.SetupCodeHash, administrator.SetupExpiresAt) = (null, hash, expires);
            await change.EndSessionsAsync(id).ConfigureAwait(false);
            await change.RecordAsync(Actor.CommandLine, AuditAction.ResetAdministrator, subject: id).ConfigureAwait(false);
            return new NewCode(code, expires);
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken) => changes.RunAsync([], async change =>
    {
        if (await change.LockAdministratorAsync(id).ConfigureAwait(false) is not { } administrator)
        {
            return false;
        }

        await change.EndSessionsAsync(id).ConfigureAwait(false);
        change.Database.Administrators.Remove(administrator);
        await change.RecordAsync(Actor.CommandLine, AuditAction.RemoveAdministrator, subject: id).ConfigureAwait(false);
        return true;
    }, cancellationToken);
}

internal static class AdministratorRows
{
    /// <summary>Signing in and everything that ends sessions do this first, so they happen one after the other.</summary>
    public static Task<Administrator?> LockAdministratorAsync(this Change change, Guid id) =>
        change.Database.Administrators.FromSql($"SELECT * FROM administrators WHERE id = {id} FOR UPDATE")
            .SingleOrDefaultAsync(CancellationToken.None);

    public static Task<int> EndSessionsAsync(this Change change, Guid administrator, Guid? except = null) =>
        change.Database.AdminSessions.Where(session => session.AdministratorId == administrator && session.Id != except)
            .ExecuteDeleteAsync(CancellationToken.None);
}
