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

    public async Task<(List<ElasticFolder> folders, List<ElasticFileInfo> files)> GetFolderContentsAsync(string userId, string folderId, bool onlyOwned = true)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return (null, null);
        }

        var (access, folder) = await Folders.GetFolderAsync(userId, folderId);
        if (access is not (FileAccessResult.FullAccess or FileAccessResult.ReadOnly))
        {
            return ([], []);
        }

        var folders = await Folders.GetFoldersInFolderAsync(folderId);
        folders = folders
            .Where(f => f.UserId == userId ||
                !onlyOwned && StorageAccess.DetermineAccessForUser(userId, f) is FileAccessResult.ReadOnly)
            .ToList();

        var files = await Folders.GetFilesInFolderAsync(folderId);
        files = files
            .Where(f => f.UserId == userId ||
                !onlyOwned && StorageAccess.DetermineAccessForUser(userId, f) is FileAccessResult.ReadOnly)
            .ToList();

        return (folders, files);
    }

    public async Task<bool> MoveFileAsync(string userId, string fileId, string newFolderId)
    {
        var (access, currentFile) = await Files.GetDocumentAsync(userId, fileId, false);
        if (access != FileAccessResult.FullAccess || currentFile is null)
        {
            return false;
        }

        var (folderAccess, currentFolder) = await Folders.GetFolderAsync(userId, currentFile.ParentId);
        if (folderAccess != FileAccessResult.FullAccess || currentFolder is null)
        {
            return false;
        }

        var (newFolderAccess, newFolder) = await Folders.GetFolderAsync(userId, newFolderId);
        if (newFolderAccess != FileAccessResult.FullAccess || newFolder is null)
        {
            return false;
        }

        currentFile.ParentId = newFolderId;
        var id = await Files.IndexDocumentAsync(userId, currentFile);
        return id == fileId;
    }

    public async Task<string> GetFullPathForFile(string userId, string fileId)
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
            if (folderAccess is not (FileAccessResult.FullAccess or FileAccessResult.ReadOnly))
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
            if (folderAccess is not (FileAccessResult.FullAccess or FileAccessResult.ReadOnly))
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
                if (access is FileAccessResult.FullAccess)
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
            if (StorageAccess.DetermineAccessForUser(userId, sourceFolder) is FileAccessResult.FullAccess)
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