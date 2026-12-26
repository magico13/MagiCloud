using MagiCommon.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace MagiCloud.Services;

public class InMemoryMessageQueueService<T> : IMessageQueueService<T> where T : notnull
{
    private readonly ConcurrentQueue<Message<T>> _queue = new();
    private readonly ConcurrentDictionary<T, byte> _queuedContents = new();

    public bool AddMessage(T messageContent) => AddMessage(new Message<T>(messageContent));

    public bool AddMessage(Message<T> message)
    {
        if (!_queuedContents.TryAdd(message.Content, 0))
        {
            return false;
        }
        _queue.Enqueue(message);
        return true;
    }

    public Message<T>? PopMessage()
    {
        if (_queue.TryPeek(out var message)
            && !(message.VisibilityTimeout.HasValue
                && message.VisibilityTimeout.Value > DateTimeOffset.Now)
            && _queue.TryDequeue(out var dequeuedMessage))
        {
            _queuedContents.TryRemove(dequeuedMessage.Content, out _);
            dequeuedMessage.RetryCount++;
            return dequeuedMessage;
        }

        return null;
    }

    public Message<T>? PeekMessage()
    {
        if (_queue.TryPeek(out var message)
            && !(message.VisibilityTimeout.HasValue
                && message.VisibilityTimeout.Value > DateTimeOffset.Now))
        {
            return message;
        }

        return null;
    }

    public IReadOnlyList<Message<T>> Snapshot() => _queue.ToArray();
}