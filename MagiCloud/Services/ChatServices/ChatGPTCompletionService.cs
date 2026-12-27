using MagiCloud.Configuration;
using MagiCommon.Extensions;
using MagiCommon.Interfaces;
using MagiCommon.Models;
using MagiCommon.Models.AssistantChat;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenAI.Responses;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace MagiCloud.Services.ChatServices;

public class ChatGPTCompletionService(
    ResponsesClient responseClient,
    ILogger<ChatGPTCompletionService> logger,
    IOptions<AssistantSettings> assistantSettings) : IChatCompletionService
{
    private static readonly HttpClient HttpClient = new();
    private readonly Dictionary<string, int?> contextWindowCache = [];

    public bool IsStateless =>
        !string.Equals(assistantSettings.Value.ApiBaseUrl, "https://api.openai.com/v1/", StringComparison.OrdinalIgnoreCase);

    public async Task<int?> GetContextWindowAsync(string model)
    {
        // Only non-OpenAI endpoints are expected to report this; OpenAI's
        // /v1/models requires auth and doesn't include context lengths.
        if (!IsStateless || string.IsNullOrWhiteSpace(model))
        {
            return null;
        }
        if (contextWindowCache.TryGetValue(model, out var cached))
        {
            return cached;
        }

        int? result = null;
        try
        {
            var url = assistantSettings.Value.ApiBaseUrl.TrimEnd('/') + "/models";
            using var response = await HttpClient.GetAsync(url).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (doc.RootElement.TryGetProperty("data", out var models) && models.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in models.EnumerateArray())
                    {
                        if (entry.TryGetProperty("id", out var id) && id.GetString() == model
                            && entry.TryGetProperty("context_length", out var length)
                            && length.TryGetInt32(out var window))
                        {
                            result = window;
                            break;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to query context window for model {Model}", model);
        }

        contextWindowCache[model] = result;
        return result;
    }

    private const string GENERAL_SYSTEM_MESSAGE = @"You're the MagiCloud assistant, a personal cloud storage website created as a one-person hobby project. Begin with a friendly hello and ask how you can help but do not start with a function.

Here is information about how the assistant should format responses. The user does not need to know this, so do not mention it unless they ask.
- Format datetimes as MM/DD/YYYY, h:mm AM/PM
- Document links: Use [link text](/view/{{ID}}) to link to a file and embed images into the chat with ![image name](/api/filecontent/{{ID}})
- The chat window supports markdown formatting.

Use the functions to answer questions about the user's files instead of guessing:
- search: find documents across the user's files by keywords. Returns document IDs and filenames.
- search_within: once you know a document ID, use this to find where specific keywords appear inside that document. Returns short excerpts around each match, with the character offset and the get_text segment number containing the match. Prefer this over get_text when the user asks about a specific topic, fact, or phrase inside a document.
- get_text: fetch a whole segment of a document's text (up to 100,000 characters). Use it when you need broad context, or when search_within returned a segment number you want to read in full.
- get_metadata: file details such as owner, size, and last modified date.
- view_image: show yourself an image file. Use it when the user asks about an image's contents, or when get_text (OCR) isn't enough. Only works for image files; it attaches the image to the next message.
- process: rerun automatic text extraction on a document. Only run it after the user confirms, and only if they ask. Requests go to the front of the processing queue.
- queue_status: see which file is currently being processed and which files are waiting, or check one document's position. Use it when the user asks about a document's processing status. No completion notification is sent automatically, so only check when asked.
- list_folder: list the files and folders directly inside a folder (omit folder_id for the root). Use it to walk the folder tree by chaining returned folder ids.
- get_time: the current time.

Chatting with user {0} (id={1}), Chat Start Time: {2}.

{3}";

    public async Task<ResponseResult> CreateCompletionAsync(ChatCompletionRequest request)
    {
        var options = ConvertToResponseCreationOptions(request);

        try
        {
            // Pass conversation history directly
            var response = await responseClient.CreateResponseAsync(options);
            return response;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to create completion");
            throw;
        }
    }

    private CreateResponseOptions ConvertToResponseCreationOptions(ChatCompletionRequest request)
    {
        var options = new CreateResponseOptions
        {
            Model = request.Model
        };
        foreach (var item in request.ConversationHistory)
            options.InputItems.Add(item);

        if (request.Temperature.HasValue)
            options.Temperature = (float)request.Temperature.Value;

        if (request.TopP.HasValue)
            options.TopP = (float)request.TopP.Value;

        if (request.MaxTokens.HasValue)
            options.MaxOutputTokenCount = request.MaxTokens.Value;

        options.ParallelToolCallsEnabled = false; // currently not supported properly

        // Only stateful OpenAI endpoints support chaining by previous response id
        if (!IsStateless && !string.IsNullOrEmpty(request.PreviousResponseId))
        {
            options.PreviousResponseId = request.PreviousResponseId;
        }

        // Configure reasoning options
        var reasoningEffort = assistantSettings.Value.ReasoningEffort?.ToLowerInvariant() switch
        {
            "low" => ResponseReasoningEffortLevel.Low,
            "medium" => ResponseReasoningEffortLevel.Medium,
            "high" => ResponseReasoningEffortLevel.High,
            _ => ResponseReasoningEffortLevel.Medium
        };

        options.ReasoningOptions = new ResponseReasoningOptions
        {
            ReasoningEffortLevel = reasoningEffort
        };

        // Only set summary verbosity if summaries are enabled
        // If not set (null), the API won't generate summaries
        if (assistantSettings.Value.IncludeReasoningSummaries)
        {
            options.ReasoningOptions.ReasoningSummaryVerbosity = ResponseReasoningSummaryVerbosity.Auto;
        }

        // Enable response storage for better context management (OpenAI only)
        options.StoredOutputEnabled = !IsStateless && assistantSettings.Value.StoreResponses;

        // Add tools/functions
        if (request.Functions != null)
        {
            var jsonOptions = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
            };

            foreach (var function in request.Functions)
            {
                var tool = ResponseTool.CreateFunctionTool(
                    functionName: function.Name,
                    functionDescription: function.Description,
                    functionParameters: BinaryData.FromObjectAsJson(function.Parameters, jsonOptions),
                    strictModeEnabled: false
                );
                options.Tools.Add(tool);
            }
        }

        return options;
    }

    public Chat CreateNewGeneralChat(
        ChatCompletionRequest initialRequest,
        string username,
        string userId,
        string additionalContext,
        ElasticFileInfo? fileContext = null)
    {
        if (string.IsNullOrEmpty(initialRequest.Model))
        {
            initialRequest.Model = assistantSettings.Value.Model;
        }
        additionalContext ??= string.Empty;
        // Reserialize to break any references
        if (fileContext is not null)
        {
            var serialized = JsonSerializer.Serialize(fileContext);
            var deserialized = JsonSerializer.Deserialize<ElasticFileInfo>(serialized);

            if (deserialized is not null)
            {
                deserialized.Hash = null;
                deserialized.Name = deserialized.GetFileName();

                var serializedContext = JsonSerializer.Serialize(deserialized);
                additionalContext += "The file context is: " + serializedContext;
            }
        }

        var finalSystemMessage = string.Format(
            GENERAL_SYSTEM_MESSAGE,
            username,
            userId,
            DateTimeOffset.Now.ToString("MM/dd/yyyy h:mm tt z"),
            additionalContext);

        return new(
            this,
            initialRequest,
            finalSystemMessage);
    }
}