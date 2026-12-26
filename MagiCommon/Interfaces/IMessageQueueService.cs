using MagiCommon.Models;
using System.Collections.Generic;

namespace MagiCloud.Services
{
    public interface IMessageQueueService<T>
    {
        bool AddMessage(T message);
        bool AddMessage(Message<T> message);
        bool AddPriorityMessage(T message);
        bool AddPriorityMessage(Message<T> message);
        Message<T>? PopMessage();
        Message<T>? PeekMessage();
        IReadOnlyList<Message<T>> Snapshot();
    }
}