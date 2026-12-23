using Goggles.OCR;
using Microsoft.Extensions.Logging;
using System;
using System.IO;
using System.Threading.Tasks;

namespace Goggles.TextExtraction;

public class ImageExtractor(ILogger<ImageExtractor> logger, IOcrEngine ocrEngine) : ITextExtractor
{
    private readonly static char[] separator = ['\n'];

    public bool IsValidForContentType(string contentType)
        => !string.IsNullOrEmpty(contentType)
            && contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);

    public bool UsesOCR => true;
    public bool UsesAudioTranscription => false;

    public async Task<ExtractionResult> ExtractTextAsync(Stream stream, string filename, string contentType)
    {
        try
        {
            var ocrResult = await ocrEngine.ExtractText(stream, filename, contentType);
            var rawText = ocrResult.Text;
            if (!string.IsNullOrWhiteSpace(rawText) && !ocrResult.IsMarkdown)
            {
                // Remove any lines that are completely empty; markdown
                // output keeps its blank lines, which separate blocks.
                var lines = rawText.Split(separator,
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                rawText = string.Join("\n", lines);
            }
            return new(rawText, contentType, ocrResult.Description);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to extract text from image");
            return new(null, contentType, null);
        }
    }
}