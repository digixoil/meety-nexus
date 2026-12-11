using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Accounts;

public static class Codes
{
    /// <summary>The user has this unused code from now on, and no other.</summary>
    public static async Task<NewCode> ReplaceCodeAsync(this Change change, Guid user, string code, byte[] hash, TimeSpan validity)
    {
        ArgumentNullException.ThrowIfNull(change);
        change.RequireLocked(user);
        DateTimeOffset expires = change.Now + validity;
        EnrolmentCode? unused = await change.Database.Codes.SingleOrDefaultAsync(row => row.UserId == user, CancellationToken.None).ConfigureAwait(false);
        if (unused is null)
        {
            change.Database.Codes.Add(new EnrolmentCode { UserId = user, CodeHash = hash, CreatedAt = change.Now, ExpiresAt = expires });
        }
        else
        {
            (unused.CodeHash, unused.CreatedAt, unused.ExpiresAt) = (hash, change.Now, expires);
        }

        return new NewCode(code, expires);
    }
}
