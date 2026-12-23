using FluentAssertions;
using MagiCommon.Interfaces;
using MagiCommon.Models;
using MagiCommon.Models.AssistantChat;
using OpenAI.Responses;
using System.ClientModel;
using System.ClientModel.Primitives;

namespace MagiCloud.Tests.Unit;

/// <summary>
/// Fake chat service that records requests and returns a canned assistant
/// message, optionally returning a function call on the first request.
/// </summary>
internal sealed class FakeChatCompletionService(bool stateless, bool returnFunctionCall = false) : IChatCompletionService
{
    public bool IsStateless { get; } = stateless;
    public List<ChatCompletionRequest> Requests { get; } = [];
    public int? InputTokenCount { get; set; }
    public bool ThrowContextLengthOnFirstCall { get; set; }

    public Task<ResponseResult> CreateCompletionAsync(ChatCompletionRequest request)
    {
        Requests.Add(request);
        if (ThrowContextLengthOnFirstCall && Requests.Count == 1)
        {
            var body = """{"error":{"message":"Message too long: 130023 tokens exceeds the 120064-token context window.","type":"invalid_request_error","param":"messages","code":"context_length_exceeded"}}""";
            throw new ClientResultException(new FakePipelineResponse(400, body), null);
        }
        var response = new ResponseResult { Id = $"resp_{Requests.Count}" };
        if (InputTokenCount is int inputTokens)
        {
            response.Usage = new ResponseTokenUsage
            {
                InputTokenCount = inputTokens,
                OutputTokenCount = 10,
                TotalTokenCount = inputTokens + 10
            };
        }
        if (returnFunctionCall && Requests.Count == 1)
        {
            response.OutputItems.Add(ResponseItem.CreateFunctionCallItem("call_1", "get_time", BinaryData.FromString("{}")));
        }
        else
        {
            response.OutputItems.Add(ResponseItem.CreateAssistantMessageItem("Hello! How can I help?"));
        }
        return Task.FromResult(response);
    }

    public Chat CreateNewGeneralChat(ChatCompletionRequest initialRequest, string username, string userId, string additionalContext, ElasticFileInfo? fileContext = null)
        => new(this, initialRequest, "system message");

    public Task<int?> GetContextWindowAsync(string model) => Task.FromResult<int?>(ReportedContextWindow);

    public int? ReportedContextWindow { get; set; }
}

internal sealed class FakePipelineResponse(int status, string body) : PipelineResponse
{
    public override int Status => status;
    public override string ReasonPhrase => status == 400 ? "Bad Request" : string.Empty;
    protected override PipelineResponseHeaders HeadersCore => null!;
    public override Stream? ContentStream { get; set; } = new MemoryStream();
    public override BinaryData Content => BinaryData.FromString(body);
    public override BinaryData BufferContent(CancellationToken cancellationToken = default) => Content;
    public override ValueTask<BinaryData> BufferContentAsync(CancellationToken cancellationToken = default)
        => ValueTask.FromResult(Content);
    public override void Dispose() { }
}

public class ChatHistoryTests
{
    private static (Chat chat, FakeChatCompletionService service) NewChat(bool stateless, bool returnFunctionCall = false)
    {
        var service = new FakeChatCompletionService(stateless, returnFunctionCall);
        var chat = service.CreateNewGeneralChat(new ChatCompletionRequest(), "user", "user-id", string.Empty);
        return (chat, service);
    }

    private static (Chat chat, FakeChatCompletionService service) NewChat(FakeChatCompletionService service)
    {
        var chat = service.CreateNewGeneralChat(new ChatCompletionRequest(), "user", "user-id", string.Empty);
        return (chat, service);
    }

    [Fact]
    public async Task Stateless_StartChat_SendsSystemPlusEmptyUserMessage()
    {
        var (chat, service) = NewChat(stateless: true);

        await chat.StartChatAsync();

        var sent = service.Requests.Single().ConversationHistory;
        sent.Should().HaveCount(2);
        (sent[0] as MessageResponseItem)!.Role.Should().Be(MessageRole.System);
        (sent[1] as MessageResponseItem)!.Role.Should().Be(MessageRole.User);
    }

    [Fact]
    public async Task Stateless_SubsequentMessages_SendFullHistory()
    {
        var (chat, service) = NewChat(stateless: true);

        await chat.StartChatAsync();
        await chat.SendUserMessage("What is the time?");

        var second = service.Requests[1];
        second.ConversationHistory.Should().HaveCount(4); // system, empty user, assistant, user
        second.ConversationHistory.Select(i => i.GetType().Name).Should()
            .ContainInOrder(
                "InternalResponsesSystemMessage",
                "InternalResponsesUserMessage",
                "InternalResponsesAssistantMessage",
                "InternalResponsesUserMessage");
    }

    [Fact]
    public async Task Stateless_FunctionResult_SendsFullHistoryIncludingFunctionCall()
    {
        var (chat, service) = NewChat(stateless: true, returnFunctionCall: true);

        await chat.StartChatAsync();
        await chat.SendFunctionResult("call_1", "get_time", "{\"time\":\"now\"}");

        var second = service.Requests[1];
        second.ConversationHistory.Should().ContainSingle(i => i is FunctionCallResponseItem);
        second.ConversationHistory.Should().ContainSingle(i => i is FunctionCallOutputResponseItem);
        ((MessageResponseItem)second.ConversationHistory[0]).Role.Should().Be(MessageRole.System);
    }

    [Fact]
    public async Task Stateful_SubsequentMessages_SendOnlyNewMessageAndChainPreviousResponse()
    {
        var (chat, service) = NewChat(stateless: false);

        await chat.StartChatAsync();
        await chat.SendUserMessage("Hello");

        var second = service.Requests[1];
        second.ConversationHistory.Should().ContainSingle();
        (second.ConversationHistory[0] as MessageResponseItem)!.Role.Should().Be(MessageRole.User);
        second.PreviousResponseId.Should().Be("resp_1");
    }

    [Fact]
    public async Task Stateless_WhenReportedUsageExceeds80PercentOfWindow_TrimsOldestHalf()
    {
        var service = new FakeChatCompletionService(stateless: true) { InputTokenCount = 100_000 };
        var (chat, _) = NewChat(service);

        await chat.StartChatAsync();       // history: system, empty user, assistant
        await chat.SendUserMessage("One"); // history: + user, assistant
        await chat.SendUserMessage("Two"); // 100k >= 80% of 120k -> trim oldest half

        var third = service.Requests[2].ConversationHistory;
        // Oldest half dropped: the empty user message and first assistant
        // reply are gone; the newest turns remain.
        third.Should().HaveCount(4);
        ((MessageResponseItem)third[0]).Role.Should().Be(MessageRole.System);
        third.Select(i => i.GetType().Name).Should().ContainInOrder(
            "InternalResponsesSystemMessage",
            "InternalResponsesUserMessage",
            "InternalResponsesAssistantMessage",
            "InternalResponsesUserMessage");
    }

    [Fact]
    public async Task Stateless_WhenUsageBelowThreshold_SendsFullHistory()
    {
        var service = new FakeChatCompletionService(stateless: true) { InputTokenCount = 50_000 };
        var (chat, _) = NewChat(service);

        await chat.StartChatAsync();
        await chat.SendUserMessage("One");
        await chat.SendUserMessage("Two");

        service.Requests[2].ConversationHistory.Should().HaveCount(6);
    }

    [Fact]
    public async Task Stateless_QueriedContextWindow_DrivesTrimThreshold()
    {
        var service = new FakeChatCompletionService(stateless: true)
        {
            InputTokenCount = 900,
            ReportedContextWindow = 1000
        };
        var (chat, _) = NewChat(service);
        if (await service.GetContextWindowAsync("model") is int window)
        {
            chat.ContextWindow = window;
        }

        await chat.StartChatAsync();
        await chat.SendUserMessage("One");
        await chat.SendUserMessage("Two"); // 900 >= 80% of 1000 -> trim

        service.Requests[2].ConversationHistory.Should().HaveCount(4);
    }

    [Fact]
    public async Task Stateless_ContextLengthError_RetriesWithTrimmedHistory()
    {
        var service = new FakeChatCompletionService(stateless: true)
        {
            ThrowContextLengthOnFirstCall = true
        };
        var (chat, _) = NewChat(service);

        var response = await chat.StartChatAsync();

        response.Should().NotBeNull();
        service.Requests.Should().HaveCount(2);
        // Retry drops the oldest half: only system + the new empty user message
        service.Requests[1].ConversationHistory.Should().HaveCount(2);
        ((MessageResponseItem)service.Requests[1].ConversationHistory[0]).Role.Should().Be(MessageRole.System);
        ((MessageResponseItem)service.Requests[1].ConversationHistory[1]).Role.Should().Be(MessageRole.User);
    }
}
