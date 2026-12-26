using System;
using MagiCloud.Storage;
using MagiCommon.Extensions;
using MagiCommon.Models;
using Microsoft.Extensions.Logging;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace MagiCloud.Services;

public class StorageManager(ILogger<StorageManager> logger,
                      IStorageFileRepository files,
                      IStorageFolderRepository folders)
{
    public IStorageFileRepository Files { get; } = files;
    public IStorageFolderRepository Folders { get; } = folders;

    public async Task<(List<ElasticFolder> folders, List<ElasticFileInfo> files)> GetFolderContentsAsync(string userId, string? folderId, bool onlyOwned = true)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return ([], []);
        }

        var (access, folder) = await Folders.GetFolderAsync(userId, folderId ?? string.Empty);
        if (access is not (FileAccessResult.FullAccess or FileAccessResult.ReadOnly))
        {
            return ([], []);
        }

        var folders = await Folders.GetFoldersInFolderAsync(folderId ?? string.Empty);
        folders = folders
            .Where(f => f.UserId == userId ||
                !onlyOwned && StorageAccess.DetermineAccessForUser(userId, f) is FileAccessResult.ReadOnly)
            .ToList();

        var files = await Folders.GetFilesInFolderAsync(folderId ?? string.Empty);
        files = files
            .Where(f => f.UserId == userId ||
                !onlyOwned && StorageAccess.DetermineAccessForUser(userId, f) is FileAccessResult.ReadOnly)
            .ToList();

        return (folders, files);
    }

    public async Task<bool> MoveFileAsync(string userId, string fileId, string? newFolderId)
    {
        var (access, currentFile) = await Files.GetDocumentAsync(userId, fileId, false);
        if (access != FileAccessResult.FullAccess || currentFile is null)
        {
            return false;
        }

        if (string.Equals(currentFile.ParentId, newFolderId ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Root items have no folder row; only validate the destination.
        var (newFolderAccess, newFolder) = await Folders.GetFolderAsync(userId, newFolderId ?? string.Empty);
        if (newFolderAccess != FileAccessResult.FullAccess
            || (newFolder is null && !string.IsNullOrWhiteSpace(newFolderId)))
        {
            return false;
        }

        currentFile.ParentId = newFolderId ?? string.Empty;
        try
        {
            var id = await Files.IndexDocumentAsync(userId, currentFile);
            return id == fileId;
        }
        catch (ArgumentException)
        {
            // Name conflict in the destination folder.
            return false;
        }
    }

    public async Task<bool> MoveFolderAsync(string userId, string folderId, string? newFolderId)
    {
        var (access, currentFolder) = await Folders.GetFolderAsync(userId, folderId);
        if (access != FileAccessResult.FullAccess || currentFolder is null)
        {
            return false;
        }

        if (string.Equals(currentFolder.ParentId, newFolderId ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Reject moving a folder into itself or one of its own descendants.
        var ancestorId = newFolderId;
        while (!string.IsNullOrWhiteSpace(ancestorId))
        {
            if (string.Equals(ancestorId, folderId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            var ancestor = await Folders.GetFolderByIdAsync(ancestorId);
            if (ancestor is null)
            {
                return false;
            }
            ancestorId = ancestor.ParentId;
        }

        var (newFolderAccess, newFolder) = await Folders.GetFolderAsync(userId, newFolderId ?? string.Empty);
        if (newFolderAccess != FileAccessResult.FullAccess
            || (newFolder is null && !string.IsNullOrWhiteSpace(newFolderId)))
        {
            return false;
        }

        currentFolder.ParentId = newFolderId ?? string.Empty;
        var id = await Folders.UpsertFolderAsync(userId, currentFolder);
        return id == folderId;
    }

    public async Task<string?> GetFullPathForFile(string userId, string fileId)
    {
        var (access, currentFile) = await Files.GetDocumentAsync(userId, fileId, false);
        if (access != FileAccessResult.FullAccess || currentFile is null)
        {
            return null;
        }

        var filePath = "/" + currentFile.GetFileName();
        var parentId = currentFile.ParentId;
        while (!string.IsNullOrWhiteSpace(parentId))
        {
            var (folderAccess, folderInfo) = await Folders.GetFolderAsync(userId, parentId);
            if (folderAccess is not (FileAccessResult.FullAccess or FileAccessResult.ReadOnly) || folderInfo is null)
            {
                logger.LogWarning(
                    "Reached folder without read access while iterating tree. User {UserId} Folder {FolderId}",
                    userId,
                    parentId);
                break;
            }
            parentId = folderInfo.ParentId;
            filePath = "/" + folderInfo.Name;
        }
        return filePath;
    }

    public async Task<List<ElasticFolder>> GetParentsForObjectAsync(string userId, ElasticObject elasticObject)
    {
        List<ElasticFolder> folderList = [];
        var parentId = elasticObject.ParentId;
        while (!string.IsNullOrWhiteSpace(parentId))
        {
            var (folderAccess, folderInfo) = await Folders.GetFolderAsync(userId, parentId);
            if (folderAccess is not (FileAccessResult.FullAccess or FileAccessResult.ReadOnly) || folderInfo is null)
            {
                logger.LogWarning(
                    "Reached folder without read access while iterating tree. User {UserId} Folder {FolderId}",
                    userId,
                    parentId);
                break;
            }
            parentId = folderInfo.ParentId;
            folderList.Add(folderInfo);
        }
        folderList.Reverse();
        return folderList;
    }

    public async Task<bool> DeleteObject(string userId, ElasticObject elasticObject, bool permanentDelete = false)
    {
        if (elasticObject is null)
        {
            return false;
        }
        if (elasticObject is ElasticFileInfo)
        {
            if (permanentDelete)
            {
                return await Files.DeleteFileAsync(userId, elasticObject.Id) == FileAccessResult.FullAccess;
            }
            else
            {
                var (access, sourceFile) = await Files.GetDocumentAsync(userId, elasticObject.Id, false);
                if (access is FileAccessResult.FullAccess && sourceFile is not null)
                {
                    sourceFile.IsDeleted = true;
                    var id = await Files.IndexDocumentAsync(userId, sourceFile);
                    return id == elasticObject.Id;
                }
                else
                {
                    return false;
                }
            }
        }
        else if (elasticObject is ElasticFolder)
        {
            var sourceFolder = await Folders.GetFolderByIdAsync(elasticObject.Id);
            var (folders, files) = await GetFolderContentsAsync(userId, elasticObject.Id, true);
            if (sourceFolder is not null && StorageAccess.DetermineAccessForUser(userId, sourceFolder) is FileAccessResult.FullAccess)
            {
                if (permanentDelete)
                {
                    if (folders.Count > 0 || files.Count > 0)
                    {
                        logger.LogWarning("Cannot delete folder with ID {FolderId} because it still has children", elasticObject.Id);
                        return false;
                    }
                    return await Folders.DeleteFolderAsync(userId, elasticObject.Id) == FileAccessResult.FullAccess;
                }
                else
                {
                    foreach (var file in files)
                    {
                        logger.LogInformation("Recursively deleting file {Id} from folder {FolderId}", file.Id, elasticObject.Id);
                        await DeleteObject(userId, file, false);
                    }
                    foreach (var folder in folders)
                    {
                        logger.LogInformation("Recursively deleting folder {Id} from folder {FolderId}", folder.Id, elasticObject.Id);
                        await DeleteObject(userId, folder, false);
                    }

                    sourceFolder.IsDeleted = true;
                    var id = await Folders.UpsertFolderAsync(userId, sourceFolder);
                    return id == elasticObject.Id;
                }
            }

            return false;
        }
        else
        {
            return false;
        }
    }
}