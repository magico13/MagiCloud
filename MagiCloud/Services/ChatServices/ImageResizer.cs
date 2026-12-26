using SkiaSharp;
using System;
using System.IO;

namespace MagiCloud.Services.ChatServices;

/// <summary>
/// Decodes an image and re-encodes it as a JPEG no larger than the given
/// maximum dimension, bounding vision-token cost for chat attachments.
/// </summary>
public static class ImageResizer
{
    public static byte[]? ToJpeg(Stream input, int maxDimension = 1280, int quality = 80)
    {
        using var original = SKBitmap.Decode(input);
        if (original is null)
        {
            return null;
        }

        var scale = Math.Min(1.0, (double)maxDimension / Math.Max(original.Width, original.Height));
        using var bitmap = scale >= 1.0
            ? original
            : original.Resize(new SKImageInfo(
                Math.Max(1, (int)Math.Round(original.Width * scale)),
                Math.Max(1, (int)Math.Round(original.Height * scale))),
                new SKSamplingOptions(SKFilterMode.Linear));

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        return data.ToArray();
    }
}
