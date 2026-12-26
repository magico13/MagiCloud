using MagiCommon.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace MagiCloud.Storage;

public class StorageFolderRepository(
    IDbContextFactory<StorageDbContext> dbFactory,
    ILogger<StorageFolderRepository> logger,
    IShareRepository? shares = null) : IStorageFolderRepository
{
    private const int MaxResults = 10000;

    public async Task<string?> UpsertFolderAsync(string userId, ElasticFolder folder)
    {
        if (string.IsNullOrWhiteSpace(folder.Name) || string.IsNullOrWhiteSpace(userId))
        {
            return null;
        }

        folder.UserId = userId;
        folder.ParentId ??= string.Empty;

        if (!string.IsNullOrWhiteSpace(folder.Id))
        {
            var (access, _) = await GetFolderAsync(userId, folder.Id);
            if (access is not FileAccessResult.NotFound and not FileAccessResult.FullAccess)
            {
                return null;
            }
        }

        var parentId = folder.ParentId;
        var (parentAccess, _) = await GetFolderAsync(userId, parentId);
        if (parentAccess != FileAccessResult.FullAccess)
        {
            return null;
        }

        if (parentAccess is FileAccessResult.FullAccess)
        {
            var siblingFolders = (await GetFoldersInFolderAsync(parentId)).Where(f => f.UserId == userId);
            foreach (var siblingFolder in siblingFolders)
            {
                if (string.Equals(siblingFolder.Name, folder.Name, StringComparison.OrdinalIgnoreCase)
                    && siblingFolder.Id != folder.Id)
                {
                    return null;
                }
            }
            var siblingFiles = (await GetFilesInFolderAsync(parentId)).Where(f => f.UserId == userId);
            foreach (var siblingFile in siblingFiles)
            {
                if (siblingFile.Name == folder.Name && string.IsNullOrWhiteSpace(siblingFile.Extension))
                {
                    return null;
                }
            }
        }

        folder.LastUpdated = DateTimeOffset.Now;
        await using var db = await dbFactory.CreateDbContextAsync();
        var existing = string.IsNullOrWhiteSpace(folder.Id)
            ? null
            : await db.Folders.FirstOrDefaultAsync(f => f.Id == folder.Id);
        if (existing is not null)
        {
            db.Entry(existing).CurrentValues.SetValues(folder);
            await db.SaveChangesAsync();
            return existing.Id;
        }
        if (string.IsNullOrWhiteSpace(folder.Id))
        {
            folder.Id = Guid.NewGuid().ToString("N");
        }
        db.Folders.Add(folder);
        await db.SaveChangesAsync();
        return folder.Id;
    }

    public async Task<List<ElasticFileInfo>> GetFilesInFolderAsync(string folderId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var query = db.Files.AsNoTracking().Where(f => !f.IsDeleted);
        if (string.IsNullOrWhiteSpace(folderId))
        {
            query = query.Where(f => f.ParentId == null || f.ParentId == string.Empty);
        }
        else
        {
            query = query.Where(f => f.ParentId == folderId);
        }
        var files = await query
            .OrderByDescending(f => f.LastUpdated)
            .Take(MaxResults)
            .ToListAsync();
        foreach (var file in files)
        {
            file.Text = null;
        }
        logger.LogInformation("GetFilesInFolderAsync({FolderId}) returned {Count} files.", folderId ?? "(root)", files.Count);
        return files;
    }

    public async Task<(FileAccessResult accessLevel, ElasticFolder? folder)> GetFolderAsync(string userId, string folderId)
    {
        if (string.IsNullOrWhiteSpace(folderId))
        {
            return (accessLevel: FileAccessResult.FullAccess, folder: null);
        }
        var folder = await GetFolderByIdAsync(folderId);
        if (folder is null)
        {
            return (accessLevel: FileAccessResult.NotFound, folder: null);
        }
        var hasShareGrant = shares is not null && !string.IsNullOrWhiteSpace(userId)
            && await shares.HasGrantAsync(folder.Id, userId);
        var accessLevel = StorageAccess.DetermineAccessForUser(userId, folder, hasShareGrant);
        return accessLevel switch
        {
            FileAccessResult.FullAccess or FileAccessResult.ReadOnly => (accessLevel, folder),
            _ => (accessLevel: FileAccessResult.NotPermitted, folder: null),
        };
    }

    public async Task<List<ElasticFolder>> GetFoldersAsync(string userId, bool? deleted = null)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var query = db.Folders.AsNoTracking().Where(f => f.UserId == userId);
        if (deleted.HasValue)
        {
            query = query.Where(f => f.IsDeleted == deleted.Value);
        }
        return await query
            .OrderByDescending(f => f.LastUpdated)
            .Take(MaxResults)
            .ToListAsync();
    }

    public async Task<ElasticFolder?> GetFolderByIdAsync(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return new ElasticFolder
            {
                Id = string.Empty,
                ParentId = string.Empty,
            };
        }
        await using var db = await dbFactory.CreateDbContextAsync();
        var folder = await db.Folders.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id);
        if (folder is null)
        {
            logger.LogWarning("Folder with id {Id} not found.", id);
        }
        return folder;
    }

    public async Task<List<ElasticFolder>> GetFoldersInFolderAsync(string folderId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var query = db.Folders.AsNoTracking().Where(f => !f.IsDeleted);
        if (string.IsNullOrWhiteSpace(folderId))
        {
            query = query.Where(f => f.ParentId == null || f.ParentId == string.Empty);
        }
        else
        {
            query = query.Where(f => f.ParentId == folderId);
        }
        return await query
            .OrderByDescending(f => f.LastUpdated)
            .Take(MaxResults)
            .ToListAsync();
    }

    public async Task<FileAccessResult> DeleteFolderAsync(string userId, string folderId)
    {
        var (getResult, doc) = await GetFolderAsync(userId, folderId);
        if (getResult != FileAccessResult.FullAccess || doc is null)
        {
            return getResult;
        }
        await using var db = await dbFactory.CreateDbContextAsync();
        var row = await db.Folders.FirstOrDefaultAsync(f => f.Id == folderId);
        if (row is null)
        {
            return FileAccessResult.NotFound;
        }
        db.Folders.Remove(row);
        await db.SaveChangesAsync();
        return FileAccessResult.FullAccess;
    }
}