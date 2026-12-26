using FluentAssertions;
using MagiCloud.Services;
using MagiCommon.Models;

namespace MagiCloud.Tests.Unit;

public class InMemoryMessageQueueServiceTests
{
    [Fact]
    public void PopMessage_ReturnsQueuedMessage_AndIncrementsRetryCount()
    {
        var queue = new InMemoryMessageQueueService<string>();
        queue.AddMessage("file-1");

        var message = queue.PopMessage();

        message.Should().NotBeNull();
        message!.Content.Should().Be("file-1");
        message.RetryCount.Should().Be(1);
        queue.PopMessage().Should().BeNull();
    }

    [Fact]
    public void PopMessage_WhenHeadMessageIsInVisibilityTimeout_ReturnsNullInsteadOfHanging()
    {
        // Regression: the previous implementation looped forever on a
        // message whose visibility timeout had not expired.
        var queue = new InMemoryMessageQueueService<string>();
        queue.AddMessage(new Message<string>("file-1")
        {
            VisibilityTimeout = DateTimeOffset.Now.AddMinutes(5)
        });

        queue.PopMessage().Should().BeNull();
        queue.PeekMessage().Should().BeNull();
    }

    [Fact]
    public void AddMessage_SameContentTwice_QueuesOnlyOnce()
    {
        var queue = new InMemoryMessageQueueService<string>();

        queue.AddMessage("file-1").Should().BeTrue();
        queue.AddMessage("file-1").Should().BeFalse();

        queue.Snapshot().Should().HaveCount(1);
    }

    [Fact]
    public void AddMessage_AfterPop_AllowsSameContentAgain()
    {
        var queue = new InMemoryMessageQueueService<string>();
        queue.AddMessage("file-1");
        queue.PopMessage();

        queue.AddMessage("file-1").Should().BeTrue();
        queue.Snapshot().Should().HaveCount(1);
    }

    [Fact]
    public void AddMessage_DistinctContents_AllQueuedInOrder()
    {
        var queue = new InMemoryMessageQueueService<string>();

        queue.AddMessage("file-1").Should().BeTrue();
        queue.AddMessage("file-2").Should().BeTrue();

        queue.Snapshot().Select(m => m.Content).Should().Equal("file-1", "file-2");
    }

    [Fact]
    public void PriorityMessages_AreDequeuedBeforeNormalMessages()
    {
        var queue = new InMemoryMessageQueueService<string>();
        queue.AddMessage("normal-1");
        queue.AddPriorityMessage("priority-1");
        queue.AddMessage("normal-2");

        queue.PopMessage()!.Content.Should().Be("priority-1");
        queue.PopMessage()!.Content.Should().Be("normal-1");
        queue.PopMessage()!.Content.Should().Be("normal-2");
    }

    [Fact]
    public void PriorityMessages_AreDequeuedInFifoOrder()
    {
        var queue = new InMemoryMessageQueueService<string>();
        queue.AddPriorityMessage("priority-1");
        queue.AddPriorityMessage("priority-2");
        queue.AddPriorityMessage("priority-3");

        queue.PopMessage()!.Content.Should().Be("priority-1");
        queue.PopMessage()!.Content.Should().Be("priority-2");
        queue.PopMessage()!.Content.Should().Be("priority-3");
    }

    [Fact]
    public void AddPriorityMessage_DuplicateContent_QueuesOnlyOnceAcrossTiers()
    {
        var queue = new InMemoryMessageQueueService<string>();

        queue.AddMessage("file-1").Should().BeTrue();
        queue.AddPriorityMessage("file-1").Should().BeFalse();
        queue.AddPriorityMessage("file-2").Should().BeTrue();
        queue.AddMessage("file-2").Should().BeFalse();

        queue.Snapshot().Select(m => m.Content).Should().Equal("file-2", "file-1");
    }

    [Fact]
    public void Snapshot_PutsPriorityMessagesFirstInDequeueOrder()
    {
        var queue = new InMemoryMessageQueueService<string>();
        queue.AddMessage("normal-1");
        queue.AddMessage("normal-2");
        queue.AddPriorityMessage("priority-1");
        queue.AddPriorityMessage("priority-2");

        queue.Snapshot().Select(m => m.Content).Should().Equal("priority-1", "priority-2", "normal-1", "normal-2");
    }

    [Fact]
    public void PopMessage_PriorityHeadInVisibilityTimeout_BlocksNormalMessages()
    {
        var queue = new InMemoryMessageQueueService<string>();
        queue.AddPriorityMessage(new Message<string>("priority-1")
        {
            VisibilityTimeout = DateTimeOffset.Now.AddMinutes(5)
        });
        queue.AddMessage("normal-1");

        queue.PopMessage().Should().BeNull();
    }

    [Fact]
    public void PopMessage_AfterVisibilityTimeoutExpires_ReturnsMessage()
    {
        var queue = new InMemoryMessageQueueService<string>();
        queue.AddMessage(new Message<string>("file-1")
        {
            VisibilityTimeout = DateTimeOffset.Now.AddMinutes(-1)
        });

        queue.PopMessage()!.Content.Should().Be("file-1");
    }
}