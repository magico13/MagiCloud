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
/// Progress snapshot for a re-encryption pass, reported after each file.
/// Carries only raw facts; subscribers derive ETAs from the byte counts
/// and <see cref="StartedUtc"/> themselves.
/// </summary>
public record ReencryptProgress(
    int Processed,
    int Total,
    int Rewritten,
    long BytesProcessed,
    long BytesTotal,
    DateTimeOffset StartedUtc);

/// <summary>Terminal result of a re-encryption pass, delivered exactly once to subscribers.</summary>
public record ReencryptRunResult(int Rewritten, Exception? Error);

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
    private readonly object _runLock = new();
    private bool _isReencrypting;
    private ReencryptProgress? _currentProgress;
    private readonly List<Subscription> _subscribers = new();

    public bool IsReencrypting
    {
        get { lock (_runLock) { return _isReencrypting; } }
    }

    public ReencryptProgress? CurrentProgress
    {
        get { lock (_runLock) { return _currentProgress; } }
    }

    /// <summary>
    /// Subscribes to progress and completion for the current (or next) pass.
    /// All subscriptions are dropped when a pass finishes; disposing the
    /// returned handle unsubscribes early. Subscribers run on the pass's
    /// thread-pool thread.
    /// </summary>
    public IDisposable Subscribe(Action<ReencryptProgress> onProgress, Action<ReencryptRunResult> onCompleted)
    {
        var subscription = new Subscription(this, onProgress, onCompleted);
        lock (_runLock)
        {
            _subscribers.Add(subscription);
        }
        return subscription;
    }

    private sealed class Subscription(
        ReencryptService service,
        Action<ReencryptProgress> onProgress,
        Action<ReencryptRunResult> onCompleted) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            lock (service._runLock)
            {
                service._subscribers.Remove(this);
            }
        }

        public void Report(ReencryptProgress progress) => onProgress(progress);
        public void Complete(ReencryptRunResult result) => onCompleted(result);
    }

    public async Task<EncryptionStatus> GetStatusAsync()
    {
        var counts = new Dictionary<int, int>();
        var plaintext = 0;
        foreach (var (id, _) in await GetFilesAsync())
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

    /// <summary>
    /// Returns the number of files rewritten, or -1 if a pass is already in
    /// flight (concurrent passes are rejected; subscribe first to reattach
    /// to the running pass). Progress and completion are pushed to
    /// subscribers via <see cref="Subscribe"/>.
    /// </summary>
    public async Task<int> ReencryptAllAsync()
    {
        if (!keyRing.Enabled)
        {
            throw new InvalidOperationException("No encryption keys are configured.");
        }
        lock (_runLock)
        {
            if (_isReencrypting)
            {
                return -1;
            }
            _isReencrypting = true;
            _currentProgress = null;
        }
        var rewritten = 0;
        var bytesProcessed = 0L;
        Exception? error = null;
        try
        {
            var files = await GetFilesAsync();
            // Pre-scan so the ETA can be based on bytes needing work, not
            // file count. The probe is a 17-byte header read; the per-file
            // loop re-peeks, which is negligible against the crypto I/O.
            var bytesTotal = files
                .Where(f => NeedsRewrite(f.Id))
                .Sum(f => f.Size);
            var startedAt = DateTimeOffset.UtcNow;
            for (var i = 0; i < files.Count; i++)
            {
                if (await ReencryptOneAsync(files[i].Id))
                {
                    rewritten++;
                    bytesProcessed += files[i].Size;
                }
                var snapshot = new ReencryptProgress(
                    i + 1,
                    files.Count,
                    rewritten,
                    bytesProcessed,
                    bytesTotal,
                    startedAt);
                List<Subscription> subscribers;
                lock (_runLock)
                {
                    _currentProgress = snapshot;
                    subscribers = _subscribers.ToList();
                }
                foreach (var subscriber in subscribers)
                {
                    try
                    {
                        subscriber.Report(snapshot);
                    }
                    catch
                    {
                        // A misbehaving subscriber must not abort the pass.
                    }
                }
            }
            logger.LogInformation("Re-encryption pass rewrote {Count} file(s) to key version {Version}.", rewritten, keyRing.LatestVersion);
        }
        catch (Exception ex)
        {
            error = ex;
            throw;
        }
        finally
        {
            List<Subscription> subscribers;
            lock (_runLock)
            {
                _isReencrypting = false;
                _currentProgress = null;
                subscribers = _subscribers.ToList();
                _subscribers.Clear();
            }
            foreach (var subscriber in subscribers)
            {
                try
                {
                    subscriber.Complete(new ReencryptRunResult(rewritten, error));
                }
                catch
                {
                    // A misbehaving subscriber must not abort cleanup.
                }
            }
        }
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

    private async Task<List<(string Id, long Size)>> GetFilesAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Files.AsNoTracking()
            .Where(f => !f.IsDeleted)
            .Select(f => new ValueTuple<string, long>(f.Id, f.Size))
            .ToListAsync();
    }

    private bool NeedsRewrite(string id)
    {
        var path = Path.Combine("data", id);
        try
        {
            using var probe = File.OpenRead(path);
            return !FileCipher.IsEncrypted(probe) || FileCipher.PeekVersion(probe) != keyRing.LatestVersion;
        }
        catch
        {
            // Missing or unreadable: count it as work so the ETA stays
            // conservative; the main loop will surface any real failure.
            return File.Exists(path);
        }
    }

}
