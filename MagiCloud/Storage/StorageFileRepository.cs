using MagiCommon.Extensions;
using MagiCommon.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace MagiCloud.Storage;

public class StorageFileRepository(
    IDbContextFactory<StorageDbContext> dbFactory,
    ILogger<StorageFileRepository> logger) : IStorageFileRepository
{
    private const int MaxResults = 10000;

    public async Task<List<SearchResult>> GetDocumentsAsync(string userId, bool? deleted = null)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var query = db.Files.AsQueryable();
        if (!string.IsNullOrWhiteSpace(userId))
        {
            query = query.Where(f => f.UserId == userId);
        }
        if (deleted.HasValue)
        {
            query = query.Where(f => f.IsDeleted == deleted.Value);
        }
        var rows = await query
            .OrderByDescending(f => f.LastUpdated)
            .Take(MaxResults)
            .ToListAsync();
        return rows.Select(ToSearchResult).ToList();
    }

    public async Task<(FileAccessResult, ElasticFileInfo)> GetDocumentAsync(string userId, string id, bool includeText)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var file = await db.Files.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id);
        if (file is null)
        {
            logger.LogWarning("Document with id {Id} not found.", id);
            return (FileAccessResult.NotFound, null);
        }
        if (!includeText)
        {
            file.Text = null;
        }
        var access = StorageAccess.DetermineAccessForUser(userId, file);
        return access switch
        {
            FileAccessResult.FullAccess or FileAccessResult.ReadOnly => (access, file),
            _ => (FileAccessResult.NotPermitted, null),
        };
    }

    public async Task<ElasticFileInfo> GetDocumentByIdAsync(string id, bool includeText)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var file = await db.Files.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id);
        if (file is null)
        {
            logger.LogWarning("Document with id {Id} not found.", id);
            return null;
        }
        if (!includeText)
        {
            file.Text = null;
        }
        return file;
    }

    public async Task<List<SearchResult>> SearchAsync(string userId, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }
        await using var db = await dbFactory.CreateDbContextAsync();
        var match = FtsQueryBuilder.Build(query);
        if (match is null)
        {
            return [];
        }
        await using var connection = db.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        // Explicit columns only: f.* would drag the full extracted Text
        // (up to 1MB per file) through the reader, and highlight() on the
        // Text column tokenizes it again per match.
        command.CommandText = """
            SELECT f.Id, f.ParentId, f.Name, f.UserId, f.LastUpdated, f.IsPublic,
                   f.IsDeleted, f.MimeType, f.Extension, f.Size, f.LastModified, f.Hash
            FROM Files f
            JOIN FilesFts ON FilesFts.rowid = f.rowid
            WHERE FilesFts MATCH $match
              AND f.UserId = $userId
              AND f.IsDeleted = 0
            ORDER BY bm25(FilesFts)
            LIMIT $limit
            """;
        command.Parameters.Add(new SqliteParameter("$match", match));
        command.Parameters.Add(new SqliteParameter("$userId", userId));
        command.Parameters.Add(new SqliteParameter("$limit", MaxResults));
        var results = new List<SearchResult>();
        await using var reader = await command.ExecuteReaderAsync();
        var ordinals = new Dictionary<string, int>
        {
            ["Id"] = reader.GetOrdinal("Id"),
            ["ParentId"] = reader.GetOrdinal("ParentId"),
            ["Name"] = reader.GetOrdinal("Name"),
            ["UserId"] = reader.GetOrdinal("UserId"),
            ["LastUpdated"] = reader.GetOrdinal("LastUpdated"),
            ["IsPublic"] = reader.GetOrdinal("IsPublic"),
            ["IsDeleted"] = reader.GetOrdinal("IsDeleted"),
            ["MimeType"] = reader.GetOrdinal("MimeType"),
            ["Extension"] = reader.GetOrdinal("Extension"),
            ["Size"] = reader.GetOrdinal("Size"),
            ["LastModified"] = reader.GetOrdinal("LastModified"),
            ["Hash"] = reader.GetOrdinal("Hash"),
        };
        while (await reader.ReadAsync())
        {
            var file = new ElasticFileInfo
            {
                Id = reader.GetString(ordinals["Id"]),
                ParentId = reader.GetString(ordinals["ParentId"]),
                Name = reader.GetString(ordinals["Name"]),
                UserId = reader.GetString(ordinals["UserId"]),
                LastUpdated = DateTimeOffset.Parse(reader.GetString(ordinals["LastUpdated"])),
                IsPublic = reader.GetBoolean(ordinals["IsPublic"]),
                IsDeleted = reader.GetBoolean(ordinals["IsDeleted"]),
                MimeType = reader.GetString(ordinals["MimeType"]),
                Extension = reader.GetString(ordinals["Extension"]),
                Size = reader.GetInt64(ordinals["Size"]),
                LastModified = DateTimeOffset.Parse(reader.GetString(ordinals["LastModified"])),
                Hash = reader.IsDBNull(ordinals["Hash"]) ? null : reader.GetString(ordinals["Hash"]),
                Text = null,
            };
            results.Add(new SearchResult(file));
        }
        return results;
    }

    public async Task<SearchResult> SearchWithinAsync(string userId, string query, string docId)
    {
        if (string.IsNullOrWhiteSpace(query) || string.IsNullOrWhiteSpace(docId))
        {
            return null;
        }
        var match = FtsQueryBuilder.Build(query);
        if (match is null)
        {
            return null;
        }
        await using var db = await dbFactory.CreateDbContextAsync();
        await using var connection = db.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT f.*, snippet(FilesFts, 1, '', '', ' ... ', 10) AS Highlights
            FROM Files f
            JOIN FilesFts ON FilesFts.rowid = f.rowid
            WHERE FilesFts MATCH $match
              AND f.UserId = $userId
              AND f.Id = $docId
            LIMIT 1
            """;
        command.Parameters.Add(new SqliteParameter("$match", match));
        command.Parameters.Add(new SqliteParameter("$userId", userId));
        command.Parameters.Add(new SqliteParameter("$docId", docId));
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }
        var o = new Dictionary<string, int>
        {
            ["Id"] = reader.GetOrdinal("Id"),
            ["ParentId"] = reader.GetOrdinal("ParentId"),
            ["Name"] = reader.GetOrdinal("Name"),
            ["UserId"] = reader.GetOrdinal("UserId"),
            ["LastUpdated"] = reader.GetOrdinal("LastUpdated"),
            ["IsPublic"] = reader.GetOrdinal("IsPublic"),
            ["IsDeleted"] = reader.GetOrdinal("IsDeleted"),
            ["MimeType"] = reader.GetOrdinal("MimeType"),
            ["Extension"] = reader.GetOrdinal("Extension"),
            ["Size"] = reader.GetOrdinal("Size"),
            ["LastModified"] = reader.GetOrdinal("LastModified"),
            ["Hash"] = reader.GetOrdinal("Hash"),
            ["Text"] = reader.GetOrdinal("Text"),
            ["Highlights"] = reader.GetOrdinal("Highlights"),
        };
        var file = new ElasticFileInfo
        {
            Id = reader.GetString(o["Id"]),
            ParentId = reader.GetString(o["ParentId"]),
            Name = reader.GetString(o["Name"]),
            UserId = reader.GetString(o["UserId"]),
            LastUpdated = DateTimeOffset.Parse(reader.GetString(o["LastUpdated"])),
            IsPublic = reader.GetBoolean(o["IsPublic"]),
            IsDeleted = reader.GetBoolean(o["IsDeleted"]),
            MimeType = reader.GetString(o["MimeType"]),
            Extension = reader.GetString(o["Extension"]),
            Size = reader.GetInt64(o["Size"]),
            LastModified = DateTimeOffset.Parse(reader.GetString(o["LastModified"])),
            Hash = reader.IsDBNull(o["Hash"]) ? null : reader.GetString(o["Hash"]),
            Text = reader.IsDBNull(o["Text"]) ? null : reader.GetString(o["Text"]),
        };
        var highlights = reader.GetString(o["Highlights"]);
        return new SearchResult(file)
        {
            Highlights = string.IsNullOrWhiteSpace(highlights) ? null : [highlights],
        };
    }

    public async Task<(FileAccessResult, ElasticFileInfo)> FindDocumentByNameAsync(string userId, string filename, string extension, string parentId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var file = await db.Files.AsNoTracking()
            .Where(f => f.UserId == userId
                && f.ParentId == parentId
                && f.Name.ToLower() == filename.ToLower()
                && f.Extension.ToLower() == (extension ?? string.Empty).ToLower()
                && !f.IsDeleted)
            .OrderByDescending(f => f.LastUpdated)
            .FirstOrDefaultAsync();
        if (file is null)
        {
            logger.LogInformation("Document with name {Name}.{Extension} not found.", filename, extension);
            return (FileAccessResult.NotFound, null);
        }
        file.Text = null;
        var access = StorageAccess.DetermineAccessForUser(userId, file);
        return access switch
        {
            FileAccessResult.FullAccess or FileAccessResult.ReadOnly => (access, file),
            _ => (FileAccessResult.NotPermitted, null),
        };
    }

    public async Task<string> IndexDocumentAsync(string userId, ElasticFileInfo file)
    {
        // Root items have no parent; normalize null to "" so the NOT NULL
        // column and the name-conflict check behave like the old ES repo.
        file.ParentId ??= string.Empty;
        if (file.LastModified == default)
        {
            file.LastModified = DateTimeOffset.Now;
        }
        file.LastUpdated = DateTimeOffset.Now;
        file.Hash = null;
        file.UserId = userId;

        var shouldCheckName = true;

        if (!string.IsNullOrWhiteSpace(file.Id))
        {
            var (getResult, existing) = await GetDocumentAsync(userId, file.Id, true);
            if (getResult == FileAccessResult.FullAccess)
            {
                CopyExistingAttributes(file, existing);
                shouldCheckName = !string.Equals(file.Name, existing.Name, StringComparison.CurrentCultureIgnoreCase)
                    || !string.Equals(file.ParentId, existing.ParentId, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                file.Id = null;
            }
        }

        if (shouldCheckName)
        {
            var (findResult, existingByName) = await FindDocumentByNameAsync(userId, file.Name, file.Extension, file.ParentId);
            if (findResult != FileAccessResult.NotFound)
            {
                if (findResult == FileAccessResult.FullAccess
                    && (string.IsNullOrEmpty(file.Id) || file.Id == existingByName.Id))
                {
                    file.Id = existingByName.Id;
                    CopyExistingAttributes(file, existingByName);
                    logger.LogWarning(
                        "Overwriting existing file with id {Id} and name '{Name}'",
                        file.Id,
                        file.GetFileName());
                }
                else
                {
                    logger.LogError(
                        "Unresolvable name conflict between new id {Id} and existing id {Id2} with name '{Name}'",
                        file.Id,
                        existingByName.Id,
                        file.GetFileName());

                    throw new ArgumentException($"File with name '{file.GetFileName()}' cannot be indexed due to unresolvable id conflict.");
                }
            }
        }

        await using var db = await dbFactory.CreateDbContextAsync();
        var existingRow = string.IsNullOrWhiteSpace(file.Id)
            ? null
            : await db.Files.FirstOrDefaultAsync(f => f.Id == file.Id);
        if (existingRow is not null)
        {
            db.Entry(existingRow).CurrentValues.SetValues(file);
            await db.SaveChangesAsync();
            return existingRow.Id;
        }
        if (string.IsNullOrWhiteSpace(file.Id))
        {
            file.Id = Guid.NewGuid().ToString("N");
        }
        db.Files.Add(file);
        await db.SaveChangesAsync();
        return file.Id;
    }

    public async Task<FileAccessResult> DeleteFileAsync(string userId, string id)
    {
        var (getResult, doc) = await GetDocumentAsync(userId, id, false);
        if (getResult != FileAccessResult.FullAccess || doc is null)
        {
            return getResult;
        }
        await using var db = await dbFactory.CreateDbContextAsync();
        var row = await db.Files.FirstOrDefaultAsync(f => f.Id == id);
        if (row is null)
        {
            return FileAccessResult.NotFound;
        }
        db.Files.Remove(row);
        await db.SaveChangesAsync();
        return FileAccessResult.FullAccess;
    }

    public async Task UpdateFileAttributesAsync(ElasticFileInfo file)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var existing = await db.Files.FirstOrDefaultAsync(f => f.Id == file.Id)
            ?? throw new System.IO.FileNotFoundException("Can not find file with id " + file.Id, file.Id);
        existing.Hash = file.Hash;
        existing.Size = file.Size;
        existing.MimeType = file.MimeType;
        if (!string.IsNullOrEmpty(file.Text))
        {
            existing.Text = file.Text;
        }
        await db.SaveChangesAsync();
    }

    private static SearchResult ToSearchResult(ElasticFileInfo file)
    {
        return new SearchResult(file)
        {
            Text = null,
            Highlights = null,
        };
    }

    private static void CopyExistingAttributes(ElasticFileInfo newFile, ElasticFileInfo existingFile)
    {
        newFile.Hash = existingFile?.Hash;
        newFile.Size = existingFile?.Size ?? 0;
        newFile.MimeType = existingFile?.MimeType;
        newFile.Text ??= existingFile?.Text;
        // ParentId is deliberately not copied: the caller sets the desired
        // parent (e.g. when moving a file), and copying the old value here
        // would silently undo the move.
    }
}