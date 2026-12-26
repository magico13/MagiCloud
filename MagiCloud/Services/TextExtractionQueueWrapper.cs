using MagiCommon.Models;
using System.Collections.Generic;

namespace MagiCloud.Services;

/// <summary>
/// Provides a Singleton wrapper for the text extraction queue.
/// </summary>
public class TextExtractionQueueWrapper
{
    private IMessageQueueService<string> TextExtractionQueue { get; }

    public TextExtractionQueueWrapper(IMessageQueueService<string> queueService)
    {
        TextExtractionQueue = queueService;
    }

    public bool AddFileToQueue(string fileId) => TextExtractionQueue.AddMessage(fileId);
    public Message<string>? PopMessage() => TextExtractionQueue.PopMessage();
    public IReadOnlyList<Message<string>> Snapshot() => TextExtractionQueue.Snapshot();
    internal bool AddMessage(Message<string> message) => TextExtractionQueue.AddMessage(message);
}