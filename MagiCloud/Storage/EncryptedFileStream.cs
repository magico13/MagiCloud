using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace MagiCloud.Storage;

/// <summary>
/// Read-only plaintext view over an encrypted file on disk. Decrypts one
/// 64 KiB block at a time, so seeks and HTTP range requests only touch the
/// blocks they need and memory stays flat. Length reports the plaintext
/// length; positions are in plaintext coordinates.
/// </summary>
public sealed class EncryptedFileStream : Stream
{
    private readonly FileStream _inner;
    private readonly byte[] _key;
    private readonly byte[] _nonce;
    private readonly long _cipherLength;
    private long _plaintextPosition;
    private readonly byte[] _blockBuffer = new byte[FileCipher.PlainBlockSize];
    private int _blockLength;
    private int _blockPlainStart;
    private int _currentBlock = -1;

    public EncryptedFileStream(string path, byte[] key)
    {
        _key = key;
        _inner = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        _cipherLength = _inner.Length;
        var head = new byte[17];
        if (_cipherLength < head.Length || _inner.Read(head, 0, head.Length) != head.Length)
        {
            _inner.Dispose();
            throw new InvalidDataException("File is too short to be encrypted.");
        }
        if (!head.AsSpan(0, 4).SequenceEqual(new byte[] { (byte)'M', (byte)'G', (byte)'C', (byte)'1' }))
        {
            _inner.Dispose();
            throw new InvalidDataException("File is not encrypted.");
        }
        _nonce = new byte[12];
        head.AsSpan(5).CopyTo(_nonce);
        _inner.Seek(17, SeekOrigin.Begin);
        Length = PlainLength(_cipherLength);
    }

    public override long Length { get; }

    public override long Position
    {
        get => _plaintextPosition;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;

    public override void Flush() => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin)
    {
        _plaintextPosition = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _plaintextPosition + offset,
            SeekOrigin.End => Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (_plaintextPosition < 0)
        {
            throw new IOException("Cannot seek before the beginning of the file.");
        }
        _plaintextPosition = Math.Min(_plaintextPosition, Length);
        return _plaintextPosition;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        // Fill the whole request, crossing block boundaries as needed.
        // Returning a short read mid-file is legal for Stream, but some
        // consumers (SkiaSharp's PNG decoder) treat it as EOF, which
        // truncates the decode after the first block.
        var total = 0;
        while (total < count && _plaintextPosition < Length)
        {
            var blockIndex = (int)(_plaintextPosition / FileCipher.PlainBlockSize);
            var within = (int)(_plaintextPosition % FileCipher.PlainBlockSize);
            if (blockIndex != _currentBlock)
            {
                LoadBlock(blockIndex);
            }
            var toCopy = Math.Min(count - total, _blockLength - within);
            if (toCopy <= 0)
            {
                break;
            }
            Array.Copy(_blockBuffer, within, buffer, offset + total, toCopy);
            _plaintextPosition += toCopy;
            total += toCopy;
        }
        return total;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => Task.FromResult(Read(buffer, offset, count));

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var rented = System.Buffers.ArrayPool<byte>.Shared.Rent(buffer.Length);
        try
        {
            var read = Read(rented, 0, buffer.Length);
            rented.AsSpan(0, read).CopyTo(buffer.Span);
            return ValueTask.FromResult(read);
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
        }
        base.Dispose(disposing);
    }

    private void LoadBlock(int blockIndex)
    {
        var cipherStart = 17 + (long)blockIndex * (FileCipher.PlainBlockSize + FileCipher.TagSize);
        var remaining = _cipherLength - cipherStart;
        if (remaining <= 0)
        {
            _blockLength = 0;
            _currentBlock = blockIndex;
            return;
        }
        var cipherLength = (int)Math.Min(remaining, FileCipher.PlainBlockSize + FileCipher.TagSize);
        var cipher = new byte[cipherLength];
        _inner.Seek(cipherStart, SeekOrigin.Begin);
        var read = 0;
        while (read < cipherLength)
        {
            var n = _inner.Read(cipher, read, cipherLength - read);
            if (n == 0)
            {
                break;
            }
            read += n;
        }
        if (read <= FileCipher.TagSize)
        {
            throw new InvalidDataException($"Truncated encrypted block {blockIndex}.");
        }
        using (var aes = new AesGcm(_key, FileCipher.TagSize))
        {
            aes.Decrypt(BlockNonce(blockIndex), new ReadOnlySpan<byte>(cipher, 0, read - FileCipher.TagSize), new ReadOnlySpan<byte>(cipher, read - FileCipher.TagSize, FileCipher.TagSize), _blockBuffer.AsSpan(0, read - FileCipher.TagSize));
        }
        _blockLength = read - FileCipher.TagSize;
        _blockPlainStart = blockIndex * FileCipher.PlainBlockSize;
        _currentBlock = blockIndex;
    }

    private static long PlainLength(long cipherLength)
    {
        var afterHeader = Math.Max(0, cipherLength - 17);
        var blocks = (afterHeader + FileCipher.PlainBlockSize + FileCipher.TagSize - 1) / (FileCipher.PlainBlockSize + FileCipher.TagSize);
        return Math.Max(0, afterHeader - blocks * (long)FileCipher.TagSize);
    }

    private byte[] BlockNonce(int blockIndex)
    {
        var nonce = new byte[12];
        _nonce.CopyTo(nonce, 0);
        for (var i = 0; i < 8; i++)
        {
            nonce[4 + i] = (byte)(blockIndex >> (56 - 8 * i));
        }
        return nonce;
    }
}
