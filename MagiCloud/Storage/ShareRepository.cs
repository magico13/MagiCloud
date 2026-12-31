using Microsoft.EntityFrameworkCore;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace MagiCloud.Storage;

public class ShareRepository(IDbContextFactory<StorageDbContext> dbFactory) : IShareRepository
{
    public async Task<List<ShareGrant>> GetGrantsForItemAsync(string itemId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Shares.AsNoTracking()
            .Where(g => g.ItemId == itemId)
            .OrderBy(g => g.SharedByEmail)
            .ToListAsync();
    }

    public async Task<List<ShareGrant>> GetGrantsForItemsAsync(IEnumerable<string> itemIds)
    {
        var ids = itemIds as HashSet<string> ?? new HashSet<string>(itemIds);
        if (ids.Count == 0)
        {
            return [];
        }
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Shares.AsNoTracking()
            .Where(g => ids.Contains(g.ItemId))
            .OrderBy(g => g.ItemId)
            .ThenBy(g => g.SharedByEmail)
            .ToListAsync();
    }

    public async Task<HashSet<string>> GetGrantItemIdsAsync(IEnumerable<string> itemIds)
    {
        var ids = itemIds as HashSet<string> ?? new HashSet<string>(itemIds);
        if (ids.Count == 0)
        {
            return [];
        }
        await using var db = await dbFactory.CreateDbContextAsync();
        var result = await db.Shares.AsNoTracking()
            .Where(g => ids.Contains(g.ItemId))
            .Select(g => g.ItemId)
            .Distinct()
            .ToListAsync();
        return [.. result];
    }

    public async Task<bool> HasGrantAsync(string itemId, string granteeUserId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Shares.AsNoTracking().AnyAsync(g => g.ItemId == itemId && g.GranteeUserId == granteeUserId);
    }

    public async Task<List<string>> GetGrantedItemIdsAsync(string granteeUserId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Shares.AsNoTracking()
            .Where(g => g.GranteeUserId == granteeUserId)
            .Select(g => g.ItemId)
            .ToListAsync();
    }

    public async Task GrantAsync(string itemId, string itemType, string ownerUserId, string granteeUserId, string sharedByEmail)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        if (await db.Shares.AnyAsync(g => g.ItemId == itemId && g.GranteeUserId == granteeUserId))
        {
            return;
        }
        db.Shares.Add(new ShareGrant
        {
            ItemId = itemId,
            ItemType = itemType,
            OwnerUserId = ownerUserId,
            GranteeUserId = granteeUserId,
            SharedByEmail = sharedByEmail,
        });
        await db.SaveChangesAsync();
    }

    public async Task RevokeAsync(string itemId, string granteeUserId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var grant = await db.Shares.FirstOrDefaultAsync(g => g.ItemId == itemId && g.GranteeUserId == granteeUserId);
        if (grant is not null)
        {
            db.Shares.Remove(grant);
            await db.SaveChangesAsync();
        }
    }
}
