using System.Threading.RateLimiting;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Administration;

/// <param name="Actor">Who it is.</param>
/// <param name="Name">Of the administrator.</param>
/// <param name="EndsAt">If nobody does anything until then.</param>
public sealed record SignedInAdministrator(Actor Actor, string Name, DateTimeOffset EndsAt);

/// <param name="Token">For the cookie. Shown only here.</param>
/// <param name="Who">Who has signed in.</param>
public sealed record NewSession(string Token, SignedInAdministrator Who);

public enum PasswordOutcome
{
    Done,

    /// <summary>Unknown name, wrong password, no password yet: nobody learns which.</summary>
    Refused,
    TooManyAttempts,
}

/// <summary>Administrators sign in with name and password, for a short time.</summary>
public sealed partial class AdminSessions : IDisposable
{
    public const int MinPasswordLength = 12;
    public const int MaxPasswordLength = 128;

    internal static readonly TimeSpan ConfirmedFor = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Unused = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan Longest = TimeSpan.FromHours(12);

    /// <summary>"Last used" is not written more often.</summary>
    private static readonly TimeSpan Precision = TimeSpan.FromSeconds(10);

    /// <summary>For each name, whether it exists or not. The wait is short: otherwise a stranger could lock
    /// out the administrator.</summary>
    private const int AttemptsPerMinute = 20;

    /// <summary>More than this would only fill the database. The log names them all.</summary>
    private const int RecordedFailuresPerHour = 100;

    private readonly Changes _changes;
    private readonly IDbContextFactory<NexusDbContext> _contexts;
    private readonly TimeProvider _time;
    private readonly ILogger<AdminSessions> _logger;
    private readonly PasswordHasher<Administrator> _passwords =
        new(Options.Create(new PasswordHasherOptions { IterationCount = 210_000 }));

    private readonly string _nobodysHash;

    private readonly PartitionedRateLimiter<string> _attempts = PartitionedRateLimiter.Create<string, string>(name =>
        RateLimitPartition.GetSlidingWindowLimiter(name, _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = AttemptsPerMinute,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 6,
            QueueLimit = 0,
        }));

    private readonly FixedWindowRateLimiter _recordedFailures = new(new FixedWindowRateLimiterOptions
    {
        PermitLimit = RecordedFailuresPerHour,
        Window = TimeSpan.FromHours(1),
        QueueLimit = 0,
    });

    public AdminSessions(Changes changes, IDbContextFactory<NexusDbContext> contexts, TimeProvider time, ILogger<AdminSessions> logger)
    {
        (_changes, _contexts, _time, _logger) = (changes, contexts, time, logger);
        _nobodysHash = _passwords.HashPassword(null!, Secrets.NewToken());
    }

    public static bool IsPossiblePassword(string? password) => password is { Length: >= MinPasswordLength and <= MaxPasswordLength };

    internal static DateTimeOffset EndOf(AdminSession session) => EndOf(session.CreatedAt, session.LastUsedAt);

    /// <returns>The session exists only if the outcome is <see cref="PasswordOutcome.Done"/>.</returns>
    public async Task<(PasswordOutcome Outcome, NewSession? Session)> SignInAsync(string? name, string? password, CancellationToken cancellationToken)
    {
        string? key = Names.LoginKey(name);
        if (!MayTry(key ?? string.Empty))
        {
            return (PasswordOutcome.TooManyAttempts, null);
        }

        Administrator? administrator = await ReadAsync(
            database => database.Administrators.SingleOrDefaultAsync(row => row.NameKey == key, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (!Fits(administrator, password))
        {
            Metrics.SignIns.Add(1, new("who", "administrator"), new("outcome", "refused"));
            await RecordFailureAsync(AuditAction.SignIn, administrator?.Id, cancellationToken).ConfigureAwait(false);
            return (PasswordOutcome.Refused, null);
        }

        string token = Secrets.NewToken();
        NewSession? session = await _changes.RunAsync([], async change =>
        {
            Administrator? now = await change.LockAdministratorAsync(administrator!.Id).ConfigureAwait(false);
            return now?.PasswordHash == administrator.PasswordHash && now is not null
                ? await BeginAsync(change, now, token, AuditAction.SignIn).ConfigureAwait(false)
                : null; // Reset or removed in between.
        }, cancellationToken).ConfigureAwait(false);
        Metrics.SignIns.Add(1, new("who", "administrator"), new("outcome", session is null ? "refused" : "done"));
        return (session is null ? PasswordOutcome.Refused : PasswordOutcome.Done, session);
    }

    /// <summary>Sets the first password, or a new one after a reset, and signs in.</summary>
    /// <param name="code">From the setup link.</param>
    /// <param name="password">See <see cref="IsPossiblePassword"/>.</param>
    /// <param name="cancellationToken">See <see cref="Changes.RunAsync"/>.</param>
    /// <returns><c>null</c> if the code is unknown, used or too old.</returns>
    public async Task<NewSession?> FinishSetupAsync(string? code, string password, CancellationToken cancellationToken)
    {
        byte[]? codeHash = Secrets.HashCode(code);
        Guid? id = codeHash is null ? null : await ReadAsync(
            database => database.Administrators.Where(row => row.SetupCodeHash == codeHash).Select(row => (Guid?)row.Id).SingleOrDefaultAsync(cancellationToken),
            cancellationToken).ConfigureAwait(false);
        string token = Secrets.NewToken();
        string? passwordHash = id is null ? null : _passwords.HashPassword(null!, password);
        NewSession? session = id is null ? null : await _changes.RunAsync([], async change =>
        {
            if (await change.LockAdministratorAsync(id.Value).ConfigureAwait(false) is not { } administrator
                || administrator.SetupCodeHash?.AsSpan().SequenceEqual(codeHash) != true || administrator.SetupExpiresAt <= change.Now)
            {
                return null;
            }

            (administrator.PasswordHash, administrator.SetupCodeHash, administrator.SetupExpiresAt) = (passwordHash, null, null);
            return await BeginAsync(change, administrator, token, AuditAction.Setup).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        if (session is null)
        {
            await RecordFailureAsync(AuditAction.Setup, id, cancellationToken).ConfigureAwait(false);
        }

        return session;
    }

    /// <param name="token">From the cookie.</param>
    /// <param name="byPerson">The request was caused by somebody at the page, so the session goes on. A page
    /// that only asks for news does not keep it alive.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <returns><c>null</c> if the session is unknown or has ended.</returns>
    public async Task<SignedInAdministrator?> FindAsync(string? token, bool byPerson, CancellationToken cancellationToken)
    {
        if (Secrets.HashToken(token) is not { } hash)
        {
            return null;
        }

        var found = await ReadAsync(
            database => database.AdminSessions.Where(session => session.TokenHash == hash)
                .Join(database.Administrators, session => session.AdministratorId, administrator => administrator.Id, (session, administrator) => new { Session = session, administrator.Name })
                .SingleOrDefaultAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        DateTimeOffset now = _time.GetUtcNow();
        if (found is null || EndOf(found.Session) <= now)
        {
            return null;
        }

        DateTimeOffset used = found.Session.LastUsedAt;
        if (byPerson && now - used >= Precision)
        {
            used = await TouchAsync(found.Session, now, cancellationToken).ConfigureAwait(false);
        }

        return new SignedInAdministrator(
            Actor.Administrator(found.Session.AdministratorId, found.Session.Id), found.Name, EndOf(found.Session.CreatedAt, used));
    }

    /// <summary>The password again, before something dangerous.</summary>
    public async Task<PasswordOutcome> ConfirmAsync(Actor actor, string? password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        Administrator? administrator = await ReadAsync(
            database => database.Administrators.SingleOrDefaultAsync(row => row.Id == actor.AdministratorId, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (!MayTry(administrator?.NameKey ?? string.Empty))
        {
            return PasswordOutcome.TooManyAttempts;
        }

        if (!Fits(administrator, password))
        {
            await RecordFailureAsync(AuditAction.Confirm, administrator?.Id, cancellationToken).ConfigureAwait(false);
            return PasswordOutcome.Refused;
        }

        return await _changes.RunAsync([], async change =>
        {
            if ((await change.LockAdministratorAsync(administrator!.Id).ConfigureAwait(false))?.PasswordHash != administrator.PasswordHash)
            {
                return PasswordOutcome.Refused;
            }

            await change.RecordAsync(actor, AuditAction.Confirm).ConfigureAwait(false);
            await change.Database.AdminSessions.Where(session => session.Id == actor.SessionId)
                .ExecuteUpdateAsync(set => set.SetProperty(session => session.ConfirmedAt, change.Now), CancellationToken.None).ConfigureAwait(false);
            return PasswordOutcome.Done;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Ends all other sessions of this administrator.</summary>
    /// <param name="actor">The administrator.</param>
    /// <param name="password">See <see cref="IsPossiblePassword"/>.</param>
    /// <param name="cancellationToken">See <see cref="Changes.RunAsync"/>.</param>
    public Task ChangePasswordAsync(Actor actor, string password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        string hash = _passwords.HashPassword(null!, password);
        return _changes.RunAsync([], async change =>
        {
            Administrator administrator = await change.LockAdministratorAsync(actor.AdministratorId!.Value).ConfigureAwait(false) ?? throw new SignedOutException();
            await change.RecordAsync(actor, AuditAction.ChangePassword, dangerous: true).ConfigureAwait(false);
            administrator.PasswordHash = hash;
            return await change.EndSessionsAsync(administrator.Id, except: actor.SessionId).ConfigureAwait(false);
        }, cancellationToken);
    }

    public Task SignOutAsync(Actor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return _changes.RunAsync(
            [], change => change.Database.AdminSessions.Where(session => session.Id == actor.SessionId).ExecuteDeleteAsync(CancellationToken.None), cancellationToken);
    }

    internal Task DeleteEndedAsync(CancellationToken cancellationToken) => _changes.RunAsync([], change =>
    {
        DateTimeOffset used = change.Now - Unused;
        DateTimeOffset created = change.Now - Longest;
        return change.Database.AdminSessions.Where(session => session.LastUsedAt <= used || session.CreatedAt <= created).ExecuteDeleteAsync(CancellationToken.None);
    }, cancellationToken);

    public void Dispose()
    {
        _attempts.Dispose();
        _recordedFailures.Dispose();
    }

    private static DateTimeOffset EndOf(DateTimeOffset created, DateTimeOffset used) =>
        used + Unused < created + Longest ? used + Unused : created + Longest;

    private static async Task<NewSession> BeginAsync(Change change, Administrator administrator, string token, AuditAction action)
    {
        AdminSession session = new()
        {
            Id = Guid.NewGuid(),
            AdministratorId = administrator.Id,
            TokenHash = Secrets.HashToken(token)!,
            CreatedAt = change.Now,
            LastUsedAt = change.Now,
            ConfirmedAt = change.Now,
        };
        change.Database.AdminSessions.Add(session);
        await change.Database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        Actor actor = Actor.Administrator(administrator.Id, session.Id);
        await change.RecordAsync(actor, action).ConfigureAwait(false);
        return new NewSession(token, new SignedInAdministrator(actor, administrator.Name, EndOf(session)));
    }

    private bool MayTry(string name)
    {
        using RateLimitLease lease = _attempts.AttemptAcquire(name);
        return lease.IsAcquired;
    }

    /// <summary>Takes the same time for a name that does not exist.</summary>
    private bool Fits(Administrator? administrator, string? password)
    {
        bool possible = administrator?.PasswordHash is not null && password is { Length: <= MaxPasswordLength };
        PasswordVerificationResult result = _passwords.VerifyHashedPassword(
            null!, administrator?.PasswordHash ?? _nobodysHash, password is { Length: <= MaxPasswordLength } ? password : string.Empty);
        return possible && result is not PasswordVerificationResult.Failed;
    }

    private async Task<DateTimeOffset> TouchAsync(AdminSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            await _changes.RunAsync([], change => change.Database.AdminSessions.Where(row => row.Id == session.Id && row.LastUsedAt < now)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.LastUsedAt, now), CancellationToken.None), cancellationToken).ConfigureAwait(false);
            return now;
        }
        catch (ChangeRefusedException)
        {
            return session.LastUsedAt; // Reading goes on, and the next request tries again.
        }
    }

    private async Task RecordFailureAsync(AuditAction action, Guid? administrator, CancellationToken cancellationToken)
    {
        using RateLimitLease lease = _recordedFailures.AttemptAcquire();
        if (!lease.IsAcquired)
        {
            NotRecorded(_logger, action, administrator);
            return;
        }

        await _changes.RunAsync([], change =>
        {
            change.Record(new AuditRecord { At = change.Now, Action = action, Succeeded = false, Local = false, SubjectId = administrator });
            return Task.FromResult(true);
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<T> ReadAsync<T>(Func<NexusDbContext, Task<T>> read, CancellationToken cancellationToken)
    {
        NexusDbContext database = await _contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await read(database).ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 2210, Level = LogLevel.Warning, Message = "Audit: {Action} refused for administrator {AdministratorId}. Not recorded, because there were too many")]
    private static partial void NotRecorded(ILogger logger, AuditAction action, Guid? administratorId);
}
