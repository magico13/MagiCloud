using MagiCommon.Models;
using System.Collections.Generic;

namespace MagiCloud.Services;

/// <summary>
/// Provides a Singleton wrapper for the text extraction queue.
/// </summary>
public class TextExtractionQueueWrapper
{
    private IMessageQueueService<string> TextExtractionQueue { get; }
    private readonly object _currentLock = new();
    private string? _currentFileId;

    /// <summary>
    /// File id currently being processed, if any. Messages are popped
    /// before processing, so this is the only place the in-flight file
    /// is visible.
    /// </summary>
    public string? CurrentFileId
    {
        get { lock (_currentLock) { return _currentFileId; } }
    }

    public TextExtractionQueueWrapper(IMessageQueueService<string> queueService)
    {
        TextExtractionQueue = queueService;
    }

    public bool AddFileToQueue(string fileId, bool priority = false)
        => priority ? TextExtractionQueue.AddPriorityMessage(fileId) : TextExtractionQueue.AddMessage(fileId);
    public Message<string>? PopMessage() => TextExtractionQueue.PopMessage();
    public IReadOnlyList<Message<string>> Snapshot() => TextExtractionQueue.Snapshot();
    internal bool AddMessage(Message<string> message) => TextExtractionQueue.AddMessage(message);
    internal void SetCurrentFileId(string? fileId)
    {
        lock (_currentLock) { _currentFileId = fileId; }
    }
}