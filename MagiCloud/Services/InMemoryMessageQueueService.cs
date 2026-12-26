using MagiCommon.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace MagiCloud.Services;

public class InMemoryMessageQueueService<T> : IMessageQueueService<T> where T : notnull
{
    private readonly ConcurrentQueue<Message<T>> _queue = new();
    private readonly ConcurrentQueue<Message<T>> _priorityQueue = new();
    private readonly ConcurrentDictionary<T, byte> _queuedContents = new();

    public bool AddMessage(T messageContent) => AddMessage(new Message<T>(messageContent));

    public bool AddMessage(Message<T> message) => Enqueue(_queue, message);

    public bool AddPriorityMessage(T messageContent) => AddPriorityMessage(new Message<T>(messageContent));

    public bool AddPriorityMessage(Message<T> message) => Enqueue(_priorityQueue, message);

    private bool Enqueue(ConcurrentQueue<Message<T>> queue, Message<T> message)
    {
        if (!_queuedContents.TryAdd(message.Content, 0))
        {
            return false;
        }
        queue.Enqueue(message);
        return true;
    }

    public Message<T>? PopMessage()
    {
        if (TryDequeueVisible(_priorityQueue, out var priorityMessage))
        {
            return priorityMessage;
        }
        if (_priorityQueue.TryPeek(out _))
        {
            // Priority head is waiting out a visibility timeout; keep the
            // previous single-queue behavior of not skipping ahead of it.
            return null;
        }
        return TryDequeueVisible(_queue, out var message) ? message : null;
    }

    private bool TryDequeueVisible(ConcurrentQueue<Message<T>> queue, out Message<T>? message)
    {
        message = null;
        if (!queue.TryPeek(out var peeked)
            || (peeked.VisibilityTimeout.HasValue && peeked.VisibilityTimeout.Value > DateTimeOffset.Now))
        {
            return false;
        }
        if (!queue.TryDequeue(out var dequeued))
        {
            return false;
        }
        _queuedContents.TryRemove(dequeued.Content, out _);
        dequeued.RetryCount++;
        message = dequeued;
        return true;
    }

    public Message<T>? PeekMessage()
    {
        if (PeekVisible(_priorityQueue, out var priorityMessage))
        {
            return priorityMessage;
        }
        if (_priorityQueue.TryPeek(out _))
        {
            return null;
        }
        return PeekVisible(_queue, out var message) ? message : null;
    }

    private bool PeekVisible(ConcurrentQueue<Message<T>> queue, out Message<T>? message)
    {
        message = null;
        if (!queue.TryPeek(out var peeked)
            || (peeked.VisibilityTimeout.HasValue && peeked.VisibilityTimeout.Value > DateTimeOffset.Now))
        {
            return false;
        }
        message = peeked;
        return true;
    }

    public IReadOnlyList<Message<T>> Snapshot() => _priorityQueue.ToArray().Concat(_queue.ToArray()).ToArray();
}
