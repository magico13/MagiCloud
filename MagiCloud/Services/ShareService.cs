using MagiCloud.Storage;
using MagiCommon.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace MagiCloud.Services;

public class ShareService(
    IStorageFileRepository files,
    IStorageFolderRepository folders,
    IShareRepository shares,
    UserManager<IdentityUser> userManager,
    ILogger<ShareService> logger)
{
    public const string FileType = "file";
    public const string FolderType = "folder";

    public async Task<List<(string Id, string Email)>> GetShareableUsersAsync(string excludeUserId)
    {
        var users = await userManager.Users
            .AsNoTracking()
            .Where(u => !string.IsNullOrEmpty(u.Email))
            .OrderBy(u => u.Email)
            .Select(u => new { u.Id, u.Email })
            .ToListAsync();
        return users
            .Where(u => !string.Equals(u.Id, excludeUserId, System.StringComparison.Ordinal))
            .Select(u => (u.Id, u.Email ?? string.Empty))
            .ToList();
    }

    /// <summary>
    /// Grantee emails per item, for many items at once. Every requested item
    /// appears in the result, with an empty list when it has no grants.
    /// </summary>
    public async Task<Dictionary<string, List<string>>> GetGranteeEmailsAsync(IEnumerable<string> itemIds)
    {
        var ids = itemIds as HashSet<string> ?? new HashSet<string>(itemIds);
        var result = ids.ToDictionary(id => id, _ => new List<string>());
        if (result.Count == 0)
        {
            return result;
        }

        var grants = await shares.GetGrantsForItemsAsync(ids);
        if (grants.Count == 0)
        {
            return result;
        }

        var granteeIds = grants.Select(g => g.GranteeUserId).Distinct().ToList();
        var emails = await userManager.Users
            .AsNoTracking()
            .Where(u => granteeIds.Contains(u.Id))
            .Select(u => new { u.Id, u.Email })
            .ToDictionaryAsync(u => u.Id, u => u.Email ?? u.Id);

        foreach (var grant in grants)
        {
            if (result.TryGetValue(grant.ItemId, out var emailsForItem))
            {
                emailsForItem.Add(emails.GetValueOrDefault(grant.GranteeUserId, grant.GranteeUserId));
            }
        }
        return result;
    }

    /// <summary>Current grants for an item, with each grantee's email resolved.</summary>
    public async Task<List<(ShareGrant Grant, string GranteeEmail)>> GetGrantsAsync(string itemId)
    {
        var grants = await shares.GetGrantsForItemAsync(itemId);
        var result = new List<(ShareGrant Grant, string GranteeEmail)>();
        foreach (var grant in grants)
        {
            var user = await userManager.FindByIdAsync(grant.GranteeUserId);
            result.Add((grant, user?.Email ?? grant.GranteeUserId));
        }
        return result;
    }

    /// <summary>Grants read-only access to this item only. Returns 1 if a grant was written, 0 if it already existed.</summary>
    public async Task<int> GrantAsync(string ownerUserId, string ownerEmail, ElasticObject item, string granteeUserId)
    {
        if (await shares.HasGrantAsync(item.Id, granteeUserId))
        {
            return 0;
        }
        await shares.GrantAsync(item.Id, item is ElasticFolder ? FolderType : FileType, ownerUserId, granteeUserId, ownerEmail);
        logger.LogInformation("Shared {ItemId} with {GranteeId}.", item.Id, granteeUserId);
        return 1;
    }

    public async Task RevokeAsync(ElasticObject item, string granteeUserId)
    {
        await shares.RevokeAsync(item.Id, granteeUserId);
        logger.LogInformation("Revoked share of {ItemId} for {GranteeId}.", item.Id, granteeUserId);
    }

    /// <summary>
    /// Sets every current descendant of the folder to match the folder's
    /// current state: the same IsPublic flag and the same grantee set.
    /// Grants that would diverge (e.g. a descendant shared with someone
    /// the folder is not shared with) are left untouched; only grants for
    /// folder grantees are added, and descendants' public flags are synced.
    /// </summary>
    public async Task SyncFolderChildrenAsync(string ownerUserId, string ownerEmail, ElasticFolder folder)
    {
        var folderGrantees = await shares.GetGrantsForItemAsync(folder.Id);
        var descendants = new List<(string Id, string Type)> { };
        await CollectDescendantsAsync(folder.Id, descendants);

        foreach (var (id, type) in descendants)
        {
            foreach (var grant in folderGrantees)
            {
                if (!await shares.HasGrantAsync(id, grant.GranteeUserId))
                {
                    await shares.GrantAsync(id, type, ownerUserId, grant.GranteeUserId, ownerEmail);
                }
            }
            if (type == FileType)
            {
                var (access, file) = await files.GetDocumentAsync(ownerUserId, id, includeText: false);
                if (access == FileAccessResult.FullAccess && file is not null && file.IsPublic != folder.IsPublic)
                {
                    file.IsPublic = folder.IsPublic;
                    await files.IndexDocumentAsync(ownerUserId, file);
                }
            }
            else
            {
                var (folderAccess, child) = await folders.GetFolderAsync(ownerUserId, id);
                if (folderAccess == FileAccessResult.FullAccess && child is not null && child.IsPublic != folder.IsPublic)
                {
                    child.IsPublic = folder.IsPublic;
                    await folders.UpsertFolderAsync(ownerUserId, child);
                }
            }
        }
        logger.LogInformation("Synced {Count} descendant(s) of folder {FolderId}.", descendants.Count, folder.Id);
    }

    private async Task CollectDescendantsAsync(string folderId, List<(string Id, string Type)> targets, List<string>? idsOnly = null)
    {
        var subfolders = await folders.GetFoldersInFolderAsync(folderId);
        var subfiles = await folders.GetFilesInFolderAsync(folderId);
        foreach (var subfolder in subfolders.Where(f => !f.IsDeleted))
        {
            targets.Add((subfolder.Id, FolderType));
            idsOnly?.Add(subfolder.Id);
            await CollectDescendantsAsync(subfolder.Id, targets, idsOnly);
        }
        foreach (var file in subfiles)
        {
            targets.Add((file.Id, FileType));
            idsOnly?.Add(file.Id);
        }
    }
}
