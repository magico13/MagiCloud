using MagiCloud.Storage;
using Microsoft.EntityFrameworkCore;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace MagiCloud.Services;

/// <summary>
/// One queued (or currently processing) file, resolved against the
/// storage database. <see cref="FileName"/>, <see cref="MimeType"/>, and
/// <see cref="OwnerUserId"/> are null when the file row no longer exists.
/// </summary>
public sealed record QueueEntry(string FileId, string? FileName, string? MimeType, string? OwnerUserId);

/// <summary>
/// Point-in-time view of the text extraction queue. <see cref="Waiting"/>
/// is in dequeue order (priority queue first, FIFO within each tier).
/// </summary>
public sealed record TextExtractionQueueSnapshot(QueueEntry? CurrentlyProcessing, IReadOnlyList<QueueEntry> Waiting);

/// <summary>
/// Resolves the extraction queue's file IDs to names/metadata in one
/// query, shared by the admin queue card and the chat assistant.
/// </summary>
public class TextExtractionQueueStatusService(
    TextExtractionQueueWrapper queue,
    IDbContextFactory<StorageDbContext> dbFactory)
{
    public async Task<TextExtractionQueueSnapshot> GetSnapshotAsync()
    {
        var currentId = queue.CurrentFileId;
        var waitingIds = queue.Snapshot().Select(m => m.Content).ToList();
        var lookupIds = new List<string>(waitingIds);
        if (currentId is not null && !lookupIds.Contains(currentId))
        {
            lookupIds.Add(currentId);
        }
        if (lookupIds.Count == 0)
        {
            return new(null, []);
        }

        await using var db = await dbFactory.CreateDbContextAsync();
        var files = await db.Files
            .Where(f => lookupIds.Contains(f.Id))
            .Select(f => new { f.Id, f.Name, f.Extension, f.MimeType, f.UserId })
            .ToListAsync();
        var fileById = files.ToDictionary(f => f.Id);

        QueueEntry Resolve(string id) => fileById.TryGetValue(id, out var file)
            ? new QueueEntry(file.Id, $"{file.Name}.{file.Extension}", file.MimeType, file.UserId)
            : new QueueEntry(id, null, null, null);

        return new(
            currentId is null ? null : Resolve(currentId),
            waitingIds.Select(Resolve).ToArray());
    }
}
