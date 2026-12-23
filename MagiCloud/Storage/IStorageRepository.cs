using MagiCommon.Models;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MagiCloud.Storage;

/// <summary>
/// SQLite-backed storage for file metadata, folders, and full-text search.
/// Replaces the former Elasticsearch repository interfaces; behavior
/// (access checks, name-conflict handling, highlighting) matches.
/// </summary>
public interface IStorageFileRepository
{
    Task<FileAccessResult> DeleteFileAsync(string userId, string id);

    Task<(FileAccessResult, ElasticFileInfo)> FindDocumentByNameAsync(string userId, string filename, string extension, string parentId);

    Task<(FileAccessResult, ElasticFileInfo)> GetDocumentAsync(string userId, string id, bool includeText);

    Task<ElasticFileInfo> GetDocumentByIdAsync(string id, bool includeText);

    Task<List<SearchResult>> GetDocumentsAsync(string userId, bool? deleted = null);

    Task<string> IndexDocumentAsync(string userId, ElasticFileInfo file);

    Task<List<SearchResult>> SearchAsync(string userId, string query);

    Task<SearchResult> SearchWithinAsync(string userId, string query, string docId);

    Task UpdateFileAttributesAsync(ElasticFileInfo file);
}

public interface IStorageFolderRepository
{
    Task<FileAccessResult> DeleteFolderAsync(string userId, string folderId);

    Task<string> UpsertFolderAsync(string userId, ElasticFolder folder);

    Task<List<ElasticFileInfo>> GetFilesInFolderAsync(string folderId);

    Task<(FileAccessResult accessLevel, ElasticFolder folder)> GetFolderAsync(string userId, string folderId);

    Task<List<ElasticFolder>> GetFoldersAsync(string userId, bool? deleted = null);

    Task<ElasticFolder> GetFolderByIdAsync(string id);

    Task<List<ElasticFolder>> GetFoldersInFolderAsync(string folderId);
}