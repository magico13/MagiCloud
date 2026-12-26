using MagiCloud.DataManager;
using MagiCloud.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace MagiCloud.Services;

public record EncryptionStatus(bool Enabled, int LatestVersion, Dictionary<int, int> FilesByVersion, int PlaintextFiles);

/// <summary>
/// Re-encrypts stored files with the latest key version. Plaintext files
/// are encrypted; encrypted files on an older version are decrypted and
/// re-encrypted. Each file is rewritten via a temp file and atomic move,
/// so a download mid-rewrite never sees a half-written file. Hash and
/// size are plaintext properties, so nothing is re-indexed.
/// </summary>
public class ReencryptService(
    IDbContextFactory<StorageDbContext> dbFactory,
    IDataManager dataManager,
    EncryptionKeyRing keyRing,
    ILogger<ReencryptService> logger)
{
    public async Task<EncryptionStatus> GetStatusAsync()
    {
        var counts = new Dictionary<int, int>();
        var plaintext = 0;
        foreach (var id in await GetFileIdsAsync())
        {
            var path = Path.Combine("data", id);
            if (!File.Exists(path))
            {
                continue;
            }
            using var probe = File.OpenRead(path);
            if (!FileCipher.IsEncrypted(probe))
            {
                plaintext++;
            }
            else
            {
                var version = FileCipher.PeekVersion(probe);
                counts[version] = counts.TryGetValue(version, out var n) ? n + 1 : 1;
            }
        }
        return new EncryptionStatus(keyRing.Enabled, keyRing.LatestVersion, counts, plaintext);
    }

    /// <summary>Returns the number of files rewritten.</summary>
    public async Task<int> ReencryptAllAsync()
    {
        if (!keyRing.Enabled)
        {
            throw new InvalidOperationException("No encryption keys are configured.");
        }
        var rewritten = 0;
        foreach (var id in await GetFileIdsAsync())
        {
            if (await ReencryptOneAsync(id))
            {
                rewritten++;
            }
        }
        logger.LogInformation("Re-encryption pass rewrote {Count} file(s) to key version {Version}.", rewritten, keyRing.LatestVersion);
        return rewritten;
    }

    private async Task<bool> ReencryptOneAsync(string id)
    {
        var path = Path.Combine("data", id);
        if (!File.Exists(path))
        {
            return false;
        }
        using (var probe = File.OpenRead(path))
        {
            if (FileCipher.IsEncrypted(probe) && FileCipher.PeekVersion(probe) == keyRing.LatestVersion)
            {
                return false;
            }
        }
        var tempPath = path + ".reencrypt-" + Guid.NewGuid().ToString("N");
        try
        {
            using var plain = dataManager.GetFile(id);
            if (plain == Stream.Null)
            {
                return false;
            }
            await using (var temp = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await FileCipher.EncryptAsync(plain, temp, keyRing.GetKey(keyRing.LatestVersion), keyRing.LatestVersion);
            }
            File.Move(tempPath, path, overwrite: true);
            return true;
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
            throw;
        }
    }

    private async Task<List<string>> GetFileIdsAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Files.AsNoTracking()
            .Where(f => !f.IsDeleted)
            .Select(f => f.Id)
            .ToListAsync();
    }
}
