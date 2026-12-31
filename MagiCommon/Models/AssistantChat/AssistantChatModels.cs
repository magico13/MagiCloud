using MagiCommon.Interfaces;
using OpenAI.Responses;
using System;
using System.ClientModel;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace MagiCommon.Models.AssistantChat;

public class Chat
{
    // Store ALL messages for display purposes
    public List<ResponseItem> ConversationHistory { get; } = [];
    private string? LastResponseId { get; set; }

    // Server-reported context usage, used to decide when to trim history.
    private int? LastInputTokenCount { get; set; }
    public int ContextWindow { get; set; } = 120_000;

    private IChatCompletionService ChatService { get; }
    private ChatCompletionRequest InitialRequest { get; }
    public string? Model => InitialRequest.Model;

    public Chat(
        IChatCompletionService chatService,
        ChatCompletionRequest initialRequest,
        string systemMessage)
    {
        ChatService = chatService;
        InitialRequest = initialRequest;

        // Add system message as a ResponseItem
        ConversationHistory.Add(ResponseItem.CreateSystemMessageItem([
            ResponseContentPart.CreateInputTextPart(systemMessage ?? string.Empty)
        ]));
    }

    // Seeds the opening assistant turn locally so the chat has something to
    // show without spending a model round-trip (and a wall of improvised
    // text) before the user has typed anything.
    public void SeedGreeting(string greeting)
    {
        ConversationHistory.Add(ResponseItem.CreateAssistantMessageItem(greeting ?? string.Empty));
    }

    public Task<ResponseResult> SendUserMessage(string messageContent)
        => SendUserMessage(messageContent, image: null);

    // Attaches an image to the user's message when there is one, so the
    // model can see the file the chat is about without a tool call.
    public async Task<ResponseResult> SendUserMessage(string messageContent, byte[]? image)
    {
        var parts = new List<ResponseContentPart>
        {
            ResponseContentPart.CreateInputTextPart(messageContent ?? string.Empty)
        };
        if (image is not null)
        {
            parts.Add(ResponseContentPart.CreateInputImagePart(
                BinaryData.FromBytes(image, "image/jpeg"),
                ResponseImageDetailLevel.Low));
        }
        var userMessage = ResponseItem.CreateUserMessageItem(parts);
        ConversationHistory.Add(userMessage); // Keep for display

        // Stateless endpoints don't chain by previous response id, so
        // send the full history; stateful ones only need the new message.
        // The first request on a stateful endpoint has no response id to
        // chain from, so it carries the system message and greeting too.
        var items = ChatService.IsStateless || LastResponseId is null
            ? HistoryForRequest()
            : new List<ResponseItem> { userMessage };

        return await SendRequestAsync(items).ConfigureAwait(false);
    }

    public Task<ResponseResult> SendFunctionResult(string callId, string functionName, string result)
        => SendFunctionResult(callId, functionName, result, image: null);

    public async Task<ResponseResult> SendFunctionResult(string callId, string functionName, string result, byte[]? image)
    {
        // Add function result to conversation history
        var functionOutput = ResponseItem.CreateFunctionCallOutputItem(
            callId: callId,
            functionOutput: result
        );
        ConversationHistory.Add(functionOutput); // Keep for display

        // Function outputs are text-only, so an attached image rides along
        // as a separate user message with an image input part.
        ResponseItem? imageMessage = null;
        if (image is not null)
        {
            imageMessage = ResponseItem.CreateUserMessageItem([
                ResponseContentPart.CreateInputImagePart(BinaryData.FromBytes(image, "image/jpeg"), ResponseImageDetailLevel.Low)
            ]);
            ConversationHistory.Add(imageMessage);
        }

        // Stateless endpoints need the full history, including the
        // function call that produced this result.
        var items = ChatService.IsStateless
            ? HistoryForRequest()
            : imageMessage is null
                ? new List<ResponseItem> { functionOutput }
                : new List<ResponseItem> { functionOutput, imageMessage };

        return await SendRequestAsync(items).ConfigureAwait(false);
    }

    private ChatCompletionRequest BuildRequest(List<ResponseItem> items) => new()
    {
        Model = InitialRequest.Model,
        ConversationHistory = items,
        Functions = InitialRequest.Functions,
        Temperature = InitialRequest.Temperature,
        TopP = InitialRequest.TopP,
        MaxTokens = InitialRequest.MaxTokens,
        User = InitialRequest.User,
        PreviousResponseId = LastResponseId // API pulls previous context via this
    };

    private async Task<ResponseResult> SendRequestAsync(List<ResponseItem> items)
    {
        try
        {
            return await SendOnceAsync(items).ConfigureAwait(false);
        }
        catch (ClientResultException ex) when (ChatService.IsStateless && IsContextLengthError(ex))
        {
            // Server rejected the request as too long: learn the real
            // window size, drop the oldest half of the history, retry once.
            LearnContextWindow(ex);
            var trimmed = DropOldestHalf(ConversationHistory);
            return await SendOnceAsync(trimmed).ConfigureAwait(false);
        }
    }

    private async Task<ResponseResult> SendOnceAsync(List<ResponseItem> items)
    {
        var response = await ChatService
            .CreateCompletionAsync(BuildRequest(items))
            .ConfigureAwait(false);

        LastResponseId = response.Id;
        if (response.Usage?.InputTokenCount is int inputTokens)
        {
            LastInputTokenCount = inputTokens;
        }

        // Add all output items to conversation history for display purposes
        foreach (var outputItem in response.OutputItems)
        {
            ConversationHistory.Add(outputItem);
        }

        return response;
    }

    // Stateless history to send, trimmed when the last request's reported
    // input size reached 80% of the server's context window.
    private List<ResponseItem> HistoryForRequest()
    {
        var history = new List<ResponseItem>(ConversationHistory);
        if (LastInputTokenCount is int used && used >= 0.8 * ContextWindow)
        {
            history = DropOldestHalf(history);
        }
        return history;
    }

    // Drop the oldest half of the non-system items, keeping the system
    // message and the most recent half. Never leaves a function result
    // whose function call was dropped.
    private static List<ResponseItem> DropOldestHalf(List<ResponseItem> history)
    {
        var trimmed = new List<ResponseItem>(history);
        var dropCount = (trimmed.Count - 1) / 2;
        for (var i = 0; i < dropCount; i++)
        {
            trimmed.RemoveAt(1);
        }
        while (trimmed.Count > 1 && trimmed[1] is FunctionCallOutputResponseItem)
        {
            trimmed.RemoveAt(1);
        }
        return trimmed;
    }

    private static bool IsContextLengthError(ClientResultException ex)
    {
        if (ex.Status != 400)
        {
            return false;
        }
        var body = ex.GetRawResponse()?.Content.ToString() ?? string.Empty;
        return body.Contains("context_length_exceeded", StringComparison.OrdinalIgnoreCase)
            || body.Contains("context window", StringComparison.OrdinalIgnoreCase);
    }

    private void LearnContextWindow(ClientResultException ex)
    {
        var body = ex.GetRawResponse()?.Content.ToString() ?? string.Empty;
        var match = Regex.Match(body, @"(\d+)-token context window");
        if (match.Success && int.TryParse(match.Groups[1].Value, out var window))
        {
            ContextWindow = window;
        }
    }
}

public class ChatCompletionRequest
{
    public string? Model { get; set; }
    public List<ResponseItem> ConversationHistory { get; set; } = new List<ResponseItem>();
    public List<Function>? Functions { get; set; }
    public double? Temperature { get; set; }
    public double? TopP { get; set; }
    public int? MaxTokens { get; set; }
    public string? User { get; set; }
    public string? PreviousResponseId { get; set; }
}

// Function definition types for tool registration
public class Function
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public FunctionParameters Parameters { get; set; }
        = new FunctionParameters();
}

public class FunctionParameters
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "object";

    [JsonPropertyName("properties")]
    public Dictionary<string, FunctionProperty> Properties { get; set; } = new Dictionary<string, FunctionProperty>();

    [JsonPropertyName("required")]
    public string[] Required { get; set; } = [];
}

public class FunctionProperty
{
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("enum")]
    public string[]? Enum { get; set; }
}