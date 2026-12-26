using MagiCloud.DataManager;
using MagiCloud.Storage;
using MagiCommon;
using MagiCommon.Models;
using Microsoft.Extensions.Logging;
using System.IO;
using System.Threading.Tasks;

namespace MagiCloud.Services;

public class FileStorageService
{
    public IDataManager DataManager { get; }
    public IStorageFileRepository Elastic { get; }
    public IHashService HashService { get; }
    public ILogger<FileStorageService> Logger { get; }
    public TextExtractionQueueWrapper ExtractionQueue { get; }

    public FileStorageService(
        IDataManager dataManager,
        IStorageFileRepository elastic,
        IHashService hashService,
        ILogger<FileStorageService> logger,
        TextExtractionQueueWrapper extractionQueue)
    {
        DataManager = dataManager;
        Elastic = elastic;
        HashService = hashService;
        Logger = logger;
        ExtractionQueue = extractionQueue;
    }

    public async Task<FileAccessResult> StoreFile(string userId, string docId, Stream stream)
    {
        var (result, doc) = await Elastic.GetDocumentAsync(userId, docId, true);
        if (result != FileAccessResult.FullAccess || doc is null)
        {
            return result;
        }
        doc.Id = docId;
        return await StoreFile(userId, doc, stream);
    }

    public async Task<FileAccessResult> StoreFile(string userId, ElasticFileInfo fileInfo, Stream stream)
    {
        if (stream is null || stream.Length < 0)
        {
            return FileAccessResult.Unknown;
        }

        var docId = await Elastic.IndexDocumentAsync(userId, fileInfo);
        var (result, doc) = await Elastic.GetDocumentAsync(userId, docId, false);
        if (doc is null)
        {
            return FileAccessResult.NotFound;
        }
        doc.Id = docId;
        if (result == FileAccessResult.FullAccess
            && doc != null
            && !string.IsNullOrWhiteSpace(doc.Id))
        {
            // document exists in db, write data to filesystem
            using var fileStream = await DataManager.WriteFileAsync(doc.Id, stream);

            // Update indexed document
            await UpdateFileAttributesAsync(fileStream, doc);
            return result;
        }
        else if (result == FileAccessResult.NotFound)
        {
            return result;
        }
        return FileAccessResult.NotPermitted;
    }

    private async Task UpdateFileAttributesAsync(Stream stream,
        ElasticFileInfo doc)
    {
        if (stream.CanSeek)
        {
            stream.Seek(0, SeekOrigin.Begin);
        }
        var hash = HashService.GenerateContentHash(stream, true);
        var oldHash = doc.Hash;
        var hashesChanged = hash != oldHash;
        doc.Hash = hash;
        doc.Size = stream.Length;
        Logger.LogInformation("Hashed file. New: {NewHash} Old: {Hash}", hash, oldHash);
        if (hashesChanged)
        {
            ExtractionQueue.AddFileToQueue(doc.Id);
        }

        await Elastic.UpdateFileAttributesAsync(doc);
    }
}