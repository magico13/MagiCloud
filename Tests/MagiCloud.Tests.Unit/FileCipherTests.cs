using FluentAssertions;
using MagiCloud.Db;
using MagiCloud.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Security.Cryptography;
using Xunit;

namespace MagiCloud.Tests.Unit;

public class FileCipherTests
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    private static readonly byte[] OtherKey = RandomNumberGenerator.GetBytes(32);

    private static byte[] MakePlaintext(int length)
    {
        var data = new byte[length];
        new Random(42).NextBytes(data);
        return data;
    }

    private static MemoryStream Encrypt(byte[] plaintext, byte[]? key = null, int version = 1)
    {
        using var input = new MemoryStream(plaintext);
        var output = new MemoryStream();
        FileCipher.EncryptAsync(input, output, key ?? Key, version).GetAwaiter().GetResult();
        output.Seek(0, SeekOrigin.Begin);
        return output;
    }

    private static byte[] Decrypt(MemoryStream ciphertext, byte[]? key = null)
    {
        var output = new MemoryStream();
        FileCipher.DecryptAsync(ciphertext, output, key ?? Key).GetAwaiter().GetResult();
        return output.ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(17)]
    [InlineData(65535)]
    [InlineData(65536)]
    [InlineData(65537)]
    [InlineData(200_000)]
    public void Round_trip_preserves_content(int length)
    {
        var plaintext = MakePlaintext(length);
        var encrypted = Encrypt(plaintext);
        FileCipher.IsEncrypted(encrypted).Should().BeTrue();
        FileCipher.PeekVersion(encrypted).Should().Be(1);
        Decrypt(encrypted).Should().Equal(plaintext);
    }

    [Fact]
    public void Wrong_key_fails_authentication()
    {
        var encrypted = Encrypt(MakePlaintext(1000));
        var act = () => Decrypt(encrypted, OtherKey);
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Tampered_ciphertext_fails_authentication()
    {
        var encrypted = Encrypt(MakePlaintext(1000));
        var bytes = encrypted.ToArray();
        bytes[50] ^= 0xFF; // inside first block's ciphertext
        var tampered = new MemoryStream(bytes);
        var act = () => Decrypt(tampered);
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public async Task Encrypted_stream_seeks_and_reads_blocks_independently()
    {
        var plaintext = MakePlaintext(200_000);
        var path = Path.Combine(Path.GetTempPath(), $"cipher-{Guid.NewGuid():N}.bin");
        try
        {
            using (var file = File.Create(path))
            {
                using var input = new MemoryStream(plaintext);
                await FileCipher.EncryptAsync(input, file, Key, 1);
            }
            using var stream = new EncryptedFileStream(path, Key);
            stream.Length.Should().Be(plaintext.Length);

            var buffer = new byte[100];
            stream.Seek(199_900, SeekOrigin.Begin);
            stream.Read(buffer, 0, 100).Should().Be(100);
            buffer.Should().Equal(plaintext.AsSpan(199_900, 100).ToArray());

            stream.Seek(65_540, SeekOrigin.Begin);
            stream.Read(buffer, 0, 10).Should().Be(10);
            buffer[..10].ToArray().Should().Equal(plaintext.AsSpan(65_540, 10).ToArray());

            stream.Seek(-10, SeekOrigin.End);
            stream.Read(buffer, 0, 10).Should().Be(10);
            buffer[..10].ToArray().Should().Equal(plaintext.AsSpan(199_990, 10).ToArray());
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task Encrypted_stream_read_fills_request_across_block_boundaries()
    {
        // Consumers such as SkiaSharp's PNG decoder treat a short read
        // mid-file as EOF; Read must keep filling across blocks.
        var plaintext = MakePlaintext(200_000);
        var path = Path.Combine(Path.GetTempPath(), $"cipher-{Guid.NewGuid():N}.bin");
        try
        {
            using (var file = File.Create(path))
            {
                using var input = new MemoryStream(plaintext);
                await FileCipher.EncryptAsync(input, file, Key, 1);
            }
            using var stream = new EncryptedFileStream(path, Key);
            var buffer = new byte[150_000];
            stream.Read(buffer, 0, buffer.Length).Should().Be(buffer.Length);
            buffer.Should().Equal(plaintext.AsSpan(0, buffer.Length).ToArray());

            stream.Seek(65_530, SeekOrigin.Begin);
            var spanning = new byte[20];
            stream.Read(spanning, 0, spanning.Length).Should().Be(spanning.Length);
            spanning.Should().Equal(plaintext.AsSpan(65_530, spanning.Length).ToArray());
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void Legacy_plaintext_is_detected()
    {
        using var plain = new MemoryStream(MakePlaintext(100));
        FileCipher.IsEncrypted(plain).Should().BeFalse();
    }

    [Fact]
    public async Task KeyRing_latest_is_highest_version()
    {
        var (ring, dbPath) = await MakeRingWithKeysAsync(
            (1, Key), (3, OtherKey));
        try
        {
            await ring.ReloadAsync();
            ring.Enabled.Should().BeTrue();
            ring.LatestVersion.Should().Be(3);
            ring.GetKey(1).Should().Equal(Key);
            var act = () => ring.GetKey(2);
            act.Should().Throw<InvalidOperationException>();
        }
        finally
        {
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    [Fact]
    public async Task KeyRing_no_keys_is_disabled()
    {
        var (ring, dbPath) = await MakeRingWithKeysAsync();
        try
        {
            await ring.ReloadAsync();
            ring.Enabled.Should().BeFalse();
            ring.LatestVersion.Should().Be(0);
        }
        finally
        {
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    [Fact]
    public async Task KeyRing_rejects_bad_key_length()
    {
        var (ring, dbPath) = await MakeRingWithKeysAsync((1, new byte[16]));
        try
        {
            var act = () => ring.ReloadAsync().GetAwaiter().GetResult();
            act.Should().Throw<InvalidOperationException>();
        }
        finally
        {
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    [Fact]
    public async Task KeyRing_create_new_key_stores_and_activates_it()
    {
        var (ring, dbPath) = await MakeRingWithKeysAsync();
        try
        {
            var version = await ring.CreateNewKeyAsync();
            version.Should().Be(1);
            ring.Enabled.Should().BeTrue();
            ring.LatestVersion.Should().Be(1);
            ring.GetKey(1).Should().HaveCount(32);

            var second = await ring.CreateNewKeyAsync();
            second.Should().Be(2);
            ring.LatestVersion.Should().Be(2);
        }
        finally
        {
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1024)]
    [InlineData(65_536)]
    [InlineData(200_000)]
    public async Task Encrypt_handles_short_reads_from_the_source_stream(int length)
    {
        // A browser upload stream hands back whatever has arrived so far; a
        // short read mid-file must not be mistaken for end-of-stream.
        var plaintext = MakePlaintext(length);
        var output = new MemoryStream();
        using (var input = new ShortReadStream(plaintext, 7_777))
        {
            await FileCipher.EncryptAsync(input, output, Key, 1);
        }
        output.Seek(0, SeekOrigin.Begin);
        Decrypt(output).Should().Equal(plaintext);
    }

    [Fact]
    public async Task Decrypt_handles_short_reads_from_the_ciphertext_stream()
    {
        var plaintext = MakePlaintext(200_000);
        var encrypted = Encrypt(plaintext);
        var output = new MemoryStream();
        using (var input = new ShortReadStream(encrypted.ToArray(), 4_099))
        {
            await FileCipher.DecryptAsync(input, output, Key);
        }
        output.ToArray().Should().Equal(plaintext);
    }

    private static async Task<(EncryptionKeyRing Ring, string DbPath)> MakeRingWithKeysAsync(params (int Version, byte[] Key)[] entries)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"identity-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;
        await using var db = new ApplicationDbContext(options);
        await db.Database.MigrateAsync();
        foreach (var (version, key) in entries)
        {
            db.EncryptionKeys.Add(new EncryptionKeyRecord
            {
                Version = version,
                Key = Convert.ToBase64String(key),
                CreatedUtc = DateTime.UtcNow,
            });
        }
        await db.SaveChangesAsync();

        var services = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(o => o.UseSqlite($"Data Source={dbPath}"))
            .BuildServiceProvider();
        var ring = new EncryptionKeyRing(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<EncryptionKeyRing>.Instance);
        return (ring, dbPath);
    }

    /// <summary>Wraps <paramref name="data"/> but never hands back more than <paramref name="maxRead"/> bytes per read.</summary>
    private sealed class ShortReadStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _maxRead;
        private int _position;

        public ShortReadStream(byte[] data, int maxRead)
        {
            _data = data;
            _maxRead = Math.Max(1, maxRead);
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _data.Length;

        public override long Position
        {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = Math.Min(Math.Min(count, _maxRead), _data.Length - _position);
            if (read <= 0)
            {
                return 0;
            }
            Array.Copy(_data, _position, buffer, offset, read);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            _position = (int)(origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _data.Length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            });
            return _position;
        }

        public override void Flush() { }
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private sealed class TestIdentityFactory(DbContextOptions<ApplicationDbContext> options) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new(options);
        public Task<ApplicationDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new ApplicationDbContext(options));
    }
}
