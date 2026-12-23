using FluentAssertions;
using MagiCloud.Services.ChatServices;
using SkiaSharp;
using System.IO;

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
    public void ToJpeg_ReturnsNullForNonImageData()
    {
        ImageResizer.ToJpeg(new MemoryStream("not an image"u8.ToArray())).Should().BeNull();
    }
}
