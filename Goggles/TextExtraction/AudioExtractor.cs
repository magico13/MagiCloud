using Goggles.Transcription;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System;
using System.IO;
using System.Threading.Tasks;

namespace Goggles.TextExtraction;

internal class AudioExtractor(
    ITranscriptionService transcriptionService,
    IAudioDurationProber durationProber,
    IOptions<GogglesConfiguration> configuration,
    ILogger<AudioExtractor> logger) : ITextExtractor
{
    public bool UsesOCR => false;
    public bool UsesAudioTranscription => true;
    public bool IsValidForContentType(string contentType)
        => !string.IsNullOrEmpty(contentType)
            && (contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
                || contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase));

    public async Task<ExtractionResult> ExtractTextAsync(Stream stream, string filename, string contentType)
    {
        var maxDuration = configuration.Value.WhisperTranscriptionConfiguration?.MaxDuration ?? TimeSpan.Zero;
        if (maxDuration > TimeSpan.Zero
            && await durationProber.ProbeDurationAsync(stream, filename) is TimeSpan duration
            && duration > maxDuration)
        {
            logger.LogWarning(
                "Skipping transcription of {Filename}: duration {Duration} exceeds maximum of {MaxDuration}.",
                filename, duration, maxDuration);
            return new(null, contentType, null);
        }

        try
        {
            var text = await transcriptionService.TranscribeStreamAsync(stream, filename, contentType);
            if (!string.IsNullOrWhiteSpace(text))
            {
                return new(text, contentType, null);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to transcribe audio. Content type was {ContentType}.", contentType);
        }
        return new(null, contentType, null);
    }
}