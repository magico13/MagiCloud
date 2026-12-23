namespace Goggles;

public class LlmOcrConfiguration
{
    /// <summary>Base URL of an OpenAI-compatible Responses API endpoint, e.g. a local llama.cpp server.</summary>
    public string? ApiBaseUrl { get; set; }
    /// <summary>Model to use for OCR and description, e.g. unsloth/Qwen4-35B-A3B-GGUF.</summary>
    public string? Model { get; set; }
    /// <summary>API key; omit for local servers that reject Authorization headers.</summary>
    public string? ApiKey { get; set; }
    /// <summary>
    /// Which engine is preferred when several are configured.
    /// Engines are tried in the order listed here, falling back to any
    /// configured engine not listed.
    /// </summary>
    public string[]? PreferredEngines { get; set; }
}
