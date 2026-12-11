using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Administration;

/// <summary>One audit record with the names of today. The record itself has only IDs.</summary>
/// <param name="Id">Grows with time.</param>
/// <param name="At">When.</param>
/// <param name="Action">What.</param>
/// <param name="Succeeded"><c>false</c>: an attempt that was refused.</param>
/// <param name="Local">On the command line of the server.</param>
/// <param name="AdministratorId">Who; <c>null</c> for the command line and for strangers.</param>
/// <param name="AdministratorName"><c>null</c> if there is no such administrator any more.</param>
/// <param name="UserId">Whom it is about.</param>
/// <param name="UserName">The login name; <c>null</c> if the user was deleted.</param>
/// <param name="SubjectId">The device, administrator or call that it is about.</param>
/// <param name="SubjectName"><c>null</c> if it does not exist any more.</param>
/// <param name="Count">How many, for actions about many.</param>
public sealed record AuditEntry(
    long Id, DateTimeOffset At, AuditAction Action, bool Succeeded, bool Local, Guid? AdministratorId, string? AdministratorName,
    Guid? UserId, string? UserName, Guid? SubjectId, string? SubjectName, int? Count);

/// <param name="From">Not before.</param>
/// <param name="To">Before this moment.</param>
/// <param name="Action">Only this one.</param>
/// <param name="User">Only about this user.</param>
/// <param name="Before">Only records with a smaller ID.</param>
public sealed record AuditQuery(DateTimeOffset? From, DateTimeOffset? To, AuditAction? Action, Guid? User, long? Before);

/// <summary>Reads the audit records. Nobody can change them here.</summary>
public sealed class AuditTrail(IDbContextFactory<NexusDbContext> contexts)
{
    public const int PageSize = 50;

    /// <returns>The newest first, and whether there are older ones.</returns>
    public async Task<(IReadOnlyList<AuditEntry> Records, bool More)> ReadAsync(AuditQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            (DateTimeOffset? from, DateTimeOffset? to) = (query.From?.ToUniversalTime(), query.To?.ToUniversalTime());
            List<AuditEntry> found = await database.AuditRecords
                .Where(record => (from == null || record.At >= from) && (to == null || record.At < to)
                    && (query.Action == null || record.Action == query.Action) && (query.User == null || record.UserId == query.User)
                    && (query.Before == null || record.Id < query.Before))
                .OrderByDescending(record => record.Id).Take(PageSize + 1)
                .Select(record => new AuditEntry(
                    record.Id, record.At, record.Action, record.Succeeded, record.Local,
                    record.AdministratorId, database.Administrators.Where(row => row.Id == record.AdministratorId).Select(row => row.Name).SingleOrDefault(),
                    record.UserId, database.Users.Where(row => row.Id == record.UserId).Select(row => row.LoginName).SingleOrDefault(),
                    record.SubjectId,
                    database.Administrators.Where(row => row.Id == record.SubjectId).Select(row => row.Name).SingleOrDefault()
                        ?? database.Devices.Where(row => row.Id == record.SubjectId).Select(row => row.Name).SingleOrDefault(),
                    record.Count))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            return ([.. found.Take(PageSize)], found.Count > PageSize);
        }
    }
}
