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
    public async Task SeedGreeting_AddsAssistantTurnWithoutCallingTheModel()
    {
        var (chat, service) = NewChat(stateless: true);

        chat.SeedGreeting("Hello there");

        service.Requests.Should().BeEmpty();
        chat.ConversationHistory.Should().HaveCount(2); // system + greeting
    }

    [Fact]
    public async Task Stateless_FirstUserMessage_SendsSystemGreetingAndUserMessage()
    {
        var (chat, service) = NewChat(stateless: true);

        chat.SeedGreeting("Hello there");
        await chat.SendUserMessage("What is the time?");

        var sent = service.Requests.Single().ConversationHistory;
        sent.Should().HaveCount(3); // system, greeting, user
        (sent[0] as MessageResponseItem)!.Role.Should().Be(MessageRole.System);
        (sent[2] as MessageResponseItem)!.Role.Should().Be(MessageRole.User);
    }

    [Fact]
    public async Task Stateless_SubsequentMessages_SendFullHistory()
    {
        var (chat, service) = NewChat(stateless: true);

        chat.SeedGreeting("Hello there");
        await chat.SendUserMessage("One");
        await chat.SendUserMessage("What is the time?");

        var second = service.Requests[1];
        second.ConversationHistory.Should().HaveCount(5); // system, greeting, user, assistant, user
        second.ConversationHistory.Select(i => i.GetType().Name).Should()
            .ContainInOrder(
                "InternalResponsesSystemMessage",
                "InternalResponsesAssistantMessage",
                "InternalResponsesUserMessage",
                "InternalResponsesAssistantMessage",
                "InternalResponsesUserMessage");
    }

    [Fact]
    public async Task Stateless_UserMessageWithImage_SendsImagePartAlongsideText()
    {
        var (chat, service) = NewChat(stateless: true);

        chat.SeedGreeting("Hello there");
        await chat.SendUserMessage("What is this?", [1, 2, 3]);

        var sent = service.Requests.Single().ConversationHistory;
        var userMessage = (MessageResponseItem)sent[2];
        userMessage.Role.Should().Be(MessageRole.User);
        userMessage.Content.Should().Contain(part => part.Kind == ResponseContentPartKind.InputImage);
        userMessage.Content.Should().Contain(part => part.Kind == ResponseContentPartKind.InputText && part.Text == "What is this?");
    }

    [Fact]
    public async Task Stateless_FunctionResult_SendsFullHistoryIncludingFunctionCall()
    {
        var (chat, service) = NewChat(stateless: true, returnFunctionCall: true);

        chat.SeedGreeting("Hello there");
        await chat.SendUserMessage("What time is it?");
        await chat.SendFunctionResult("call_1", "get_time", "{\"time\":\"now\"}");

        var second = service.Requests[1];
        second.ConversationHistory.Should().ContainSingle(i => i is FunctionCallResponseItem);
        second.ConversationHistory.Should().ContainSingle(i => i is FunctionCallOutputResponseItem);
        ((MessageResponseItem)second.ConversationHistory[0]).Role.Should().Be(MessageRole.System);
    }

    [Fact]
    public async Task Stateful_FirstMessage_CarriesSystemAndGreetingSinceThereIsNoResponseToChain()
    {
        var (chat, service) = NewChat(stateless: false);

        chat.SeedGreeting("Hello there");
        await chat.SendUserMessage("Hello");

        var first = service.Requests.Single();
        first.ConversationHistory.Should().HaveCount(3); // system, greeting, user
        first.PreviousResponseId.Should().BeNull();
    }

    [Fact]
    public async Task Stateful_SubsequentMessages_SendOnlyNewMessageAndChainPreviousResponse()
    {
        var (chat, service) = NewChat(stateless: false);

        chat.SeedGreeting("Hello there");
        await chat.SendUserMessage("Hello");
        await chat.SendUserMessage("Hello again");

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

        chat.SeedGreeting("Hello there"); // history: system, greeting
        await chat.SendUserMessage("One"); // history: + user, assistant
        await chat.SendUserMessage("Two"); // 100k >= 80% of 120k -> trim oldest half

        var second = service.Requests[1].ConversationHistory;
        // Oldest half dropped: the greeting and first exchange are gone,
        // leaving the system message plus the newest turns.
        second.Should().HaveCount(3);
        ((MessageResponseItem)second[0]).Role.Should().Be(MessageRole.System);
        ((MessageResponseItem)second[^1]).Role.Should().Be(MessageRole.User);
    }

    [Fact]
    public async Task Stateless_WhenUsageBelowThreshold_SendsFullHistory()
    {
        var service = new FakeChatCompletionService(stateless: true) { InputTokenCount = 50_000 };
        var (chat, _) = NewChat(service);

        chat.SeedGreeting("Hello there");
        await chat.SendUserMessage("One");
        await chat.SendUserMessage("Two");

        service.Requests[1].ConversationHistory.Should().HaveCount(5);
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

        chat.SeedGreeting("Hello there");
        await chat.SendUserMessage("One");
        await chat.SendUserMessage("Two"); // 900 >= 80% of 1000 -> trim

        service.Requests[1].ConversationHistory.Should().HaveCount(3);
    }

    [Fact]
    public async Task Stateless_ContextLengthError_RetriesWithTrimmedHistory()
    {
        var service = new FakeChatCompletionService(stateless: true)
        {
            ThrowContextLengthOnFirstCall = true
        };
        var (chat, _) = NewChat(service);

        chat.SeedGreeting("Hello there");
        var response = await chat.SendUserMessage("Hello");

        response.Should().NotBeNull();
        service.Requests.Should().HaveCount(2);
        // Retry drops the oldest half: system, greeting, and the first user
        // message collapse down to just system plus the newest user message
        service.Requests[1].ConversationHistory.Should().HaveCount(2);
        ((MessageResponseItem)service.Requests[1].ConversationHistory[0]).Role.Should().Be(MessageRole.System);
        ((MessageResponseItem)service.Requests[1].ConversationHistory[1]).Role.Should().Be(MessageRole.User);
    }
}
