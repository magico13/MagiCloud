using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace MagiCloud.Storage;

/// <summary>
/// Segmented AES-256-GCM encryption for files on disk. Layout:
/// a 17-byte header (magic, key version, 12-byte nonce) followed by
/// fixed 64 KiB plaintext blocks, each stored as ciphertext plus a 16-byte
/// authentication tag. Nonces are derived from the file nonce and the block
/// index, so any block can be decrypted independently — reads stay
/// seekable and memory-flat. Files without the magic are treated as
/// legacy plaintext.
/// </summary>
public static class FileCipher
{
    public const int PlainBlockSize = 64 * 1024;
    public const int TagSize = 16;
    private const int HeaderSize = 17;
    private static readonly byte[] Magic = { (byte)'M', (byte)'G', (byte)'C', (byte)'1' };

    public static bool IsEncrypted(Stream stream)
    {
        if (!stream.CanSeek || stream.Length < HeaderSize)
        {
            return false;
        }
        var position = stream.Position;
        try
        {
            stream.Seek(0, SeekOrigin.Begin);
            var head = new byte[Magic.Length];
            if (stream.Read(head, 0, head.Length) != head.Length)
            {
                return false;
            }
            return head.AsSpan().SequenceEqual(Magic);
        }
        finally
        {
            stream.Seek(position, SeekOrigin.Begin);
        }
    }

    public static int PeekVersion(Stream stream)
    {
        if (!IsEncrypted(stream))
        {
            throw new InvalidDataException("File is not encrypted.");
        }
        stream.Seek(Magic.Length, SeekOrigin.Begin);
        return stream.ReadByte();
    }

    /// <summary>Encrypts <paramref name="plaintext"/> into <paramref name="ciphertext"/> with the given key version. Reads forward only; seeks to the start when the input supports it.</summary>
    public static async Task EncryptAsync(Stream plaintext, Stream ciphertext, byte[] key, int version, CancellationToken cancellationToken = default)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var header = new byte[HeaderSize];
        Magic.CopyTo(header, 0);
        header[Magic.Length] = (byte)version;
        nonce.CopyTo(header, Magic.Length + 1);
        await ciphertext.WriteAsync(header, cancellationToken);

        if (plaintext.CanSeek)
        {
            plaintext.Seek(0, SeekOrigin.Begin);
        }
        var buffer = new byte[PlainBlockSize];
        var blockIndex = 0;
        while (true)
        {
            // Only a full read means EOF here; a stream may legitimately hand
            // back a partial read and still have more to come.
            var read = await ReadFillAsync(plaintext, buffer, cancellationToken);
            if (read == 0)
            {
                break;
            }
            var outBuffer = new byte[read + TagSize];
            using (var aes = new AesGcm(key, TagSize))
            {
                aes.Encrypt(BlockNonce(nonce, blockIndex), new ReadOnlySpan<byte>(buffer, 0, read), new Span<byte>(outBuffer, 0, read), new Span<byte>(outBuffer, read, TagSize));
            }
            await ciphertext.WriteAsync(outBuffer.AsMemory(0, read + TagSize), cancellationToken);
            blockIndex++;
        }
    }

    /// <summary>Reads until <paramref name="buffer"/> is full or the stream ends, so a short read is never mistaken for EOF.</summary>
    private static async Task<int> ReadFillAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken);
            if (read == 0)
            {
                break;
            }
            total += read;
        }
        return total;
    }

    /// <summary>Decrypts <paramref name="ciphertext"/> (verified against the header) into <paramref name="plaintext"/>.</summary>
    public static async Task DecryptAsync(Stream ciphertext, Stream plaintext, byte[] key, CancellationToken cancellationToken = default)
    {
        if (!ciphertext.CanSeek || !ciphertext.CanRead)
        {
            throw new InvalidOperationException("Decryption requires a seekable input stream.");
        }
        var nonce = new byte[12];
        ciphertext.Seek(0, SeekOrigin.Begin);
        var head = new byte[HeaderSize];
        if (ciphertext.Read(head, 0, head.Length) != head.Length || !head.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw new InvalidDataException("File is not encrypted.");
        }
        head.AsSpan(Magic.Length + 1).CopyTo(nonce);

        var buffer = new byte[PlainBlockSize + TagSize];
        var blockIndex = 0;
        while (true)
        {
            var read = await ReadFillAsync(ciphertext, buffer, cancellationToken);
            if (read == 0)
            {
                break;
            }
            if (read <= TagSize)
            {
                throw new InvalidDataException($"Truncated encrypted block {blockIndex} (only {read} bytes).");
            }
            var outBuffer = new byte[read - TagSize];
            using (var aes = new AesGcm(key, TagSize))
            {
                aes.Decrypt(BlockNonce(nonce, blockIndex), new ReadOnlySpan<byte>(buffer, 0, read - TagSize), new ReadOnlySpan<byte>(buffer, read - TagSize, TagSize), outBuffer);
            }
            await plaintext.WriteAsync(outBuffer.AsMemory(0, outBuffer.Length), cancellationToken);
            blockIndex++;
        }
    }

    private static byte[] BlockNonce(byte[] fileNonce, int blockIndex)
    {
        var nonce = new byte[12];
        fileNonce.CopyTo(nonce, 0);
        // Unique per block: first 4 bytes from the file nonce, last 8 are
        // the block index in big-endian.
        for (var i = 0; i < 8; i++)
        {
            nonce[4 + i] = (byte)(blockIndex >> (56 - 8 * i));
        }
        return nonce;
    }
}
