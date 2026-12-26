using MagiCloud.Db;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace MagiCloud.Storage;

/// <summary>
/// In-memory cache of the encryption keys stored in the identity
/// database. The latest version is the highest stored version; new files
/// are encrypted with it, old files are decrypted with whichever version
/// their header records. The cache is refreshed whenever keys change.
/// </summary>
public class EncryptionKeyRing(
    IServiceScopeFactory scopeFactory,
    ILogger<EncryptionKeyRing> logger)
{
    private readonly object _lock = new();
    private Dictionary<int, byte[]> _keys = new();
    private bool _loaded;

    public bool Enabled
    {
        get { lock (_lock) { return _keys.Count > 0; } }
    }

    public int LatestVersion
    {
        get
        {
            lock (_lock)
            {
                return _keys.Count == 0 ? 0 : _keys.Keys.Max();
            }
        }
    }

    public byte[] GetKey(int version)
    {
        lock (_lock)
        {
            if (_keys.TryGetValue(version, out var key))
            {
                return key;
            }
        }
        throw new InvalidOperationException($"Encryption key version {version} is not configured; files using it cannot be read.");
    }

    /// <summary>Generates and stores a new key with the next version, then refreshes the cache.</summary>
    public async Task<int> CreateNewKeyAsync()
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var next = (await db.EncryptionKeys.AsNoTracking().MaxAsync(e => (int?)e.Version) ?? 0) + 1;
        db.EncryptionKeys.Add(new EncryptionKeyRecord
        {
            Version = next,
            Key = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
            CreatedUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
        await ReloadAsync();
        logger.LogInformation("Created encryption key version {Version}.", next);
        return next;
    }

    /// <summary>Lists stored keys (version + creation date) for the admin page.</summary>
    public async Task<List<EncryptionKeyRecord>> ListKeysAsync()
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.EncryptionKeys.AsNoTracking().OrderBy(e => e.Version).ToListAsync();
    }

    public async Task ReloadAsync()
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var records = await db.EncryptionKeys.AsNoTracking().OrderBy(e => e.Version).ToListAsync();
        var parsed = new Dictionary<int, byte[]>();
        foreach (var record in records)
        {
            byte[] key;
            try
            {
                key = Convert.FromBase64String(record.Key);
            }
            catch (FormatException ex)
            {
                throw new InvalidOperationException($"Encryption key version {record.Version} is not valid Base64.", ex);
            }
            if (key.Length != 32)
            {
                throw new InvalidOperationException($"Encryption key version {record.Version} must be 32 bytes (AES-256), got {key.Length}.");
            }
            parsed[record.Version] = key;
        }
        lock (_lock)
        {
            _keys = parsed;
            _loaded = true;
        }
        if (parsed.Count == 0)
        {
            logger.LogWarning("No encryption keys stored; files will be stored as plaintext.");
        }
        else
        {
            logger.LogInformation("Loaded {Count} encryption key(s); latest version is {Latest}.", parsed.Count, LatestVersion);
        }
    }

    /// <summary>Ensures the cache is populated before first use (e.g. when the container is first resolved).</summary>
    public async Task EnsureLoadedAsync()
    {
        if (!_loaded)
        {
            await ReloadAsync();
        }
    }
}
