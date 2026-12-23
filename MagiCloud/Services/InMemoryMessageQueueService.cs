using MagiCommon.Models;
using System;
using System.Collections.Concurrent;

namespace MagiCloud.Services;

public class InMemoryMessageQueueService<T> : IMessageQueueService<T>
{
    private readonly ConcurrentQueue<Message<T>> _queue = new();

    public void AddMessage(T messageContent) => AddMessage(new Message<T>(messageContent));

    public void AddMessage(Message<T> message) => _queue.Enqueue(message);

    public Message<T> PopMessage()
    {
        if (_queue.TryPeek(out var message)
            && !(message.VisibilityTimeout.HasValue
                && message.VisibilityTimeout.Value > DateTimeOffset.Now)
            && _queue.TryDequeue(out var dequeuedMessage))
        {
            dequeuedMessage.RetryCount++;
            return dequeuedMessage;
        }

        return null;
    }

    public Message<T> PeekMessage()
    {
        if (_queue.TryPeek(out var message)
            && !(message.VisibilityTimeout.HasValue
                && message.VisibilityTimeout.Value > DateTimeOffset.Now))
        {
            return message;
        }

        return null;
    }
}