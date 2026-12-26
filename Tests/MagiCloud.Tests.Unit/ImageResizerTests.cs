using FluentAssertions;
using MagiCloud.Services.ChatServices;
using MagiCloud.Storage;
using SkiaSharp;
using System.IO;
using System.Security.Cryptography;

namespace MagiCloud.Tests.Unit;

public class ImageResizerTests
{
    private static byte[] MakePng(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public void ToJpeg_DownscalesImagesLargerThanMaxDimension()
    {
        var jpeg = ImageResizer.ToJpeg(new MemoryStream(MakePng(2000, 1000)), maxDimension: 1280);

        jpeg.Should().NotBeNull();
        using var bitmap = SKBitmap.Decode(jpeg);
        bitmap.Width.Should().Be(1280);
        bitmap.Height.Should().Be(640);
        jpeg[0].Should().Be((byte)0xFF); // JPEG magic
        jpeg[1].Should().Be((byte)0xD8);
    }

    [Fact]
    public void ToJpeg_KeepsSmallImagesAtOriginalSize()
    {
        var jpeg = ImageResizer.ToJpeg(new MemoryStream(MakePng(400, 200)), maxDimension: 1280);

        using var bitmap = SKBitmap.Decode(jpeg);
        bitmap.Width.Should().Be(400);
        bitmap.Height.Should().Be(200);
    }

    [Fact]
    public async Task ToJpeg_DecodesImageLargerThanOneCipherBlockFromEncryptedStream()
    {
        // Regression: EncryptedFileStream's short reads made SkiaSharp
        // stop decoding after the first 64 KiB block, leaving most of
        // the image black. The PNG must exceed one block on disk.
        using var bitmap = new SKBitmap(1024, 1024);
        // Pseudo-random noise so the PNG does not compress below one block.
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var hash = (uint)x * 2654435761u ^ (uint)y * 40503u;
                bitmap.SetPixel(x, y, new SKColor((byte)(hash >> 24), (byte)(hash >> 16), (byte)(hash >> 8)));
            }
        }
        using var png = SKImage.FromBitmap(bitmap).Encode(SKEncodedImageFormat.Png, 100);
        var pngBytes = png.ToArray();
        pngBytes.Length.Should().BeGreaterThan(FileCipher.PlainBlockSize);

        var key = RandomNumberGenerator.GetBytes(32);
        var path = Path.Combine(Path.GetTempPath(), $"resizer-{Guid.NewGuid():N}.png");
        try
        {
            using (var file = File.Create(path))
            using (var input = new MemoryStream(pngBytes))
            {
                await FileCipher.EncryptAsync(input, file, key, 1);
            }
            using var stream = new EncryptedFileStream(path, key);
            var jpeg = ImageResizer.ToJpeg(stream, maxDimension: 1024);

            jpeg.Should().NotBeNull();
            using var decoded = SKBitmap.Decode(jpeg);
            decoded.Should().NotBeNull();
            // The failure this guards against is a truncated decode, which
            // leaves most of the image black. Per-pixel color checks are
            // unreliable on high-frequency noise after JPEG chroma
            // subsampling, so check the sampled mean instead.
            long sum = 0;
            var count = 0;
            for (var y = 0; y < decoded.Height; y += 32)
            {
                for (var x = 0; x < decoded.Width; x += 32)
                {
                    var px = decoded.GetPixel(x, y);
                    sum += px.Red + px.Green + px.Blue;
                    count++;
                }
            }
            (sum / (double)count / 3).Should().BeGreaterThan(30);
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
    public void ToJpeg_ReturnsNullForNonImageData()
    {
        ImageResizer.ToJpeg(new MemoryStream("not an image"u8.ToArray())).Should().BeNull();
    }
}
