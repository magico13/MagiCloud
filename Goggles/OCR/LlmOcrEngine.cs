using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenAI;
using OpenAI.Responses;
using System;
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Goggles.OCR;

/// <summary>
/// OCR engine backed by a vision-capable LLM: sends the image to an
/// OpenAI-compatible Responses API endpoint and asks for the visible
/// text plus a short description of the image.
/// </summary>
public class LlmOcrEngine : IOcrEngine
{
    private const string PROMPT = """
        Look at this image. Do two things:
        1. Transcribe all visible text as Markdown, preserving the layout: use headings for titles and section headings, bullet or numbered lists for lists, Markdown tables for tabular data, bold for emphasized text, and blank lines between blocks. Keep the original reading order and wording. If there is no text, output nothing for this part.
        2. Then, after a line containing only "---DESCRIPTION---", write a brief one- or two-sentence description of what the image shows (layout, colors, objects, people, mood). Do not describe text that is already transcribed.
        Output only the transcription and the description section; no commentary.
        """;

    private readonly ILogger _logger;
    private readonly LlmOcrConfiguration _config;

    public LlmOcrEngine(ILogger<LlmOcrEngine> logger, IOptions<GogglesConfiguration> options)
    {
        _logger = logger;
        _config = options.Value.LlmOcrConfiguration;
    }

    public async Task<OcrResult> ExtractText(Stream stream, string filename, string contentType)
    {
        if (string.IsNullOrWhiteSpace(_config?.ApiBaseUrl) || string.IsNullOrWhiteSpace(_config?.Model))
        {
            _logger.LogWarning("LLM OCR is not configured.");
            return new(null, null);
        }

        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        var bytes = memory.ToArray();

        var options = new ResponsesClientOptions { Endpoint = new Uri(_config.ApiBaseUrl) };
        ResponsesClient client = string.Equals(_config.ApiBaseUrl.TrimEnd('/'), "https://api.openai.com/v1", StringComparison.OrdinalIgnoreCase)
            ? new ResponsesClient(new ApiKeyCredential(string.IsNullOrWhiteSpace(_config.ApiKey) ? "local" : _config.ApiKey), options)
            : new ResponsesClient(new NoAuthPolicy(), options);

        var request = new CreateResponseOptions
        {
            Model = _config.Model,
            InputItems =
            {
                ResponseItem.CreateUserMessageItem([
                    ResponseContentPart.CreateInputTextPart(BuildPrompt(filename)),
                    ResponseContentPart.CreateInputImagePart(
                        BinaryData.FromBytes(bytes, string.IsNullOrWhiteSpace(contentType) ? "image/png" : contentType),
                        ResponseImageDetailLevel.Low)
                ])
            }
        };

        var result = await client.CreateResponseAsync(request);
        var raw = string.Concat(result.Value.OutputItems
            .OfType<MessageResponseItem>()
            .SelectMany(m => m.Content)
            .Select(c => c.Text));
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new(null, null);
        }

        var (text, description) = SplitResult(raw);
        return new(text, description, IsMarkdown: true);
    }

    /// <summary>
    /// Builds the prompt, appending the original filename as a subject hint
    /// when one is available. The name is flattened to a single line and
    /// length-capped so a hostile filename cannot inject instructions.
    /// </summary>
    public static string BuildPrompt(string? filename)
    {
        if (string.IsNullOrWhiteSpace(filename))
        {
            return PROMPT;
        }
        var safeName = string.Join(" ", filename.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (safeName.Length > 200)
        {
            safeName = safeName[..200];
        }
        return PROMPT + $"\n\nContext: the file is named \"{safeName}\". The filename may identify the game, show, or subject; mention it in the description when it is identifiable from the image or the name. Do not copy it into the transcription unless it appears in the image.";
    }

    /// <summary>
    /// Splits the model's output into the OCR text and the description
    /// that follows the "---DESCRIPTION---" separator line.
    /// </summary>
    public static (string? Text, string? Description) SplitResult(string raw)
    {
        var idx = raw.IndexOf("---DESCRIPTION---", StringComparison.Ordinal);
        if (idx < 0)
        {
            return (raw.Trim(), null);
        }
        var text = raw[..idx].Trim();
        var description = raw[(idx + "---DESCRIPTION---".Length)..].Trim();
        return (
            string.IsNullOrWhiteSpace(text) ? null : text,
            string.IsNullOrWhiteSpace(description) ? null : description);
    }
}

/// <summary>
/// Sends no Authorization header. Local OpenAI-compatible servers reject
/// any bearer token, so non-OpenAI endpoints use this instead of a key.
/// </summary>
internal sealed class NoAuthPolicy : AuthenticationPolicy
{
    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int index)
        => pipeline[index + 1].Process(message, pipeline, index + 1);

    public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int index)
        => await pipeline[index + 1].ProcessAsync(message, pipeline, index + 1).ConfigureAwait(false);
}
