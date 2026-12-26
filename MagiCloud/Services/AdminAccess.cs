using MagiCloud.Db;
using Microsoft.EntityFrameworkCore;
using System.Threading.Tasks;

namespace MagiCloud.Services;

/// <summary>
/// The first registered account is the administrator: there is no
/// separate admin role, so admin access is determined by insertion
/// order in AspNetUsers (rowid 1).
/// </summary>
public static class AdminAccess
{
    public static async Task<string?> GetFirstUserIdAsync(ApplicationDbContext db)
        => await db.Database.SqlQueryRaw<string>("SELECT Id AS \"Value\" FROM AspNetUsers ORDER BY rowid LIMIT 1")
            .FirstOrDefaultAsync();

    public static async Task<bool> IsAdminAsync(ApplicationDbContext db, string userId)
        => !string.IsNullOrEmpty(userId)
            && string.Equals(userId, await GetFirstUserIdAsync(db), System.StringComparison.Ordinal);
}
