using MagiCloud.Storage;
using Microsoft.Extensions.Logging;
using System;
using System.IO;
using System.Threading.Tasks;

namespace MagiCloud.DataManager;

public class FileSystemDataManager(
    EncryptionKeyRing keyRing,
    ILogger<FileSystemDataManager> logger) : IDataManager
{
    private const string ROOT = "data";

    public void DeleteFile(string id)
    {
        var path = GetPath(id);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public bool FileExists(string id) => File.Exists(GetPath(id));

    public Stream GetFile(string id)
    {
        var path = GetPath(id);
        if (!File.Exists(path))
        {
            return Stream.Null;
        }
        if (!keyRing.Enabled)
        {
            return File.OpenRead(path);
        }
        using var probe = File.OpenRead(path);
        if (!FileCipher.IsEncrypted(probe))
        {
            return File.OpenRead(path);
        }
        var version = FileCipher.PeekVersion(probe);
        var key = keyRing.GetKey(version);
        logger.LogDebug("Reading encrypted file {Id} with key version {Version}.", id, version);
        return new EncryptedFileStream(path, key);
    }

    public async Task<Stream> WriteFileAsync(string id, Stream file)
    {
        Directory.CreateDirectory(ROOT);
        var path = GetPath(id);
        if (!keyRing.Enabled)
        {
            return await WritePlainAsync(path, file);
        }
        if (file.CanSeek && file.Position != 0)
        {
            file.Seek(0, SeekOrigin.Begin);
        }
        var tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var temp = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await FileCipher.EncryptAsync(file, temp, keyRing.GetKey(keyRing.LatestVersion), keyRing.LatestVersion);
            }
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
            throw;
        }
        logger.LogDebug("Wrote encrypted file {Id} with key version {Version}.", id, keyRing.LatestVersion);
        return new EncryptedFileStream(path, keyRing.GetKey(keyRing.LatestVersion));
    }

    private static async Task<Stream> WritePlainAsync(string path, Stream file)
    {
        var filestream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite);
        if (file.Position != 0 && file.CanSeek)
        {
            file.Seek(0, SeekOrigin.Begin);
        }
        else if (file.Position != 0 && !file.CanSeek)
        {
            throw new InvalidOperationException("A seekable stream is required if not at position 0");
        }

        await file.CopyToAsync(filestream);
        // rewind the filestream so it can be read again
        filestream.Seek(0, SeekOrigin.Begin);
        return filestream;
    }

    public async Task WriteFilePartAsync(string id, Stream filePart)
    {
        Directory.CreateDirectory(ROOT);
        var path = GetPath(id);
        using var filestream = File.OpenWrite(path);
        filestream.Seek(0, SeekOrigin.End);
        filePart.Seek(0, SeekOrigin.Begin);
        await filePart.CopyToAsync(filestream);
    }

    private static string GetPath(string id) => Path.Combine(ROOT, id);
}
