using FluentAssertions;
using MagiCommon.Interfaces;
using MagiCommon.Models;
using MagiCommon.Models.AssistantChat;
using OpenAI.Responses;

namespace MagiCloud.Tests.Unit;

/// <summary>
/// Fake chat service that records requests and returns a canned assistant
/// message, optionally returning a function call on the first request.
/// </summary>
internal sealed class FakeChatCompletionService(bool stateless, bool returnFunctionCall = false) : IChatCompletionService
{
    public bool IsStateless { get; } = stateless;
    public List<ChatCompletionRequest> Requests { get; } = [];

    public Task<ResponseResult> CreateCompletionAsync(ChatCompletionRequest request)
    {
        Requests.Add(request);
        var response = new ResponseResult { Id = $"resp_{Requests.Count}" };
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
}

public class ChatHistoryTests
{
    private static (Chat chat, FakeChatCompletionService service) NewChat(bool stateless, bool returnFunctionCall = false)
    {
        var service = new FakeChatCompletionService(stateless, returnFunctionCall);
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
}
