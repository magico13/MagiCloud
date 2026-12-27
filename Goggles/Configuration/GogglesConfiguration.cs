namespace Goggles;

public class GogglesConfiguration
{
    // 0 or negative means unlimited: index the full extracted text.
    public int MaxTextLength { get; set; } = 0;
    public bool EnableOCR { get; set; } = false;
    public bool EnableAudioTranscription { get; set; } = false;

    public AzureOCRConfiguration AzureOCRConfiguration { get; set; } = new();
    public LlmOcrConfiguration LlmOcrConfiguration { get; set; } = new();
    public WhisperTranscriptionConfiguration WhisperTranscriptionConfiguration { get; set; } = new();
}