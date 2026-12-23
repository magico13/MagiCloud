using MagiCommon.Models;
using MagiCommon.Models.AssistantChat;
using OpenAI.Responses;
using System.Threading.Tasks;

namespace MagiCommon.Interfaces
{
    public interface IChatCompletionService
    {
        // True when the endpoint is not OpenAI's: responses are not chained
        // by previous response id, so the full conversation history must be
        // sent with every request.
        bool IsStateless { get; }

        Task<ResponseResult> CreateCompletionAsync(ChatCompletionRequest request);
        Chat CreateNewGeneralChat(ChatCompletionRequest initialRequest, string username, string userId, string additionalContext, ElasticFileInfo? fileContext = null);

        // Context window (in tokens) for the given model, when the endpoint
        // reports it (e.g. llama.cpp /v1/models). Null when unknown.
        Task<int?> GetContextWindowAsync(string model);
    }
}