using PubSoft.Messaging.Outbox;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class InboxConsumerStatusTests
{
    [Fact]
    public void TrackerCountsLowCardinalityOutcomes()
    {
        var tracker = new InboxConsumerStatusTracker("amqp", "order-svc");

        tracker.RecordHeartbeat();
        tracker.RecordReceived();
        tracker.RecordProcessed();
        tracker.RecordReceived();
        tracker.RecordDuplicate();
        tracker.RecordReceived();
        tracker.RecordFailure("InvalidOperationException");
        tracker.RecordReceived();
        tracker.RecordDroppedInvalid();

        var snapshot = tracker.Snapshot();
        Assert.Equal("amqp", snapshot.Transport);
        Assert.Equal("order-svc", snapshot.ConsumerName);
        Assert.Equal(4, snapshot.TotalReceived);
        Assert.Equal(1, snapshot.TotalProcessed);
        Assert.Equal(1, snapshot.TotalDuplicates);
        Assert.Equal(1, snapshot.TotalFailures);
        Assert.Equal(1, snapshot.TotalDroppedInvalid);
        Assert.Equal(1, snapshot.ConsecutiveFailures);
        Assert.Equal("InvalidOperationException", snapshot.LastErrorType);
        Assert.NotNull(snapshot.LastHeartbeatUtc);
        Assert.NotNull(snapshot.LastReceivedUtc);
        Assert.NotNull(snapshot.LastProcessedUtc);
        Assert.NotNull(snapshot.LastDuplicateUtc);
        Assert.NotNull(snapshot.LastFailureUtc);
        Assert.NotNull(snapshot.LastDroppedInvalidUtc);
    }

    [Fact]
    public void SuccessfulOutcomeResetsConsecutiveFailures()
    {
        var tracker = new InboxConsumerStatusTracker("mqtt", "order-svc");
        tracker.RecordFailure("InvalidOperationException");
        tracker.RecordFailure("InvalidOperationException");
        tracker.RecordProcessed();

        Assert.Equal(0, tracker.Snapshot().ConsecutiveFailures);
        Assert.Equal(2, tracker.Snapshot().TotalFailures);
    }

    [Fact]
    public void IdentityIsBounded()
    {
        Assert.Throws<ArgumentException>(() => new InboxConsumerStatusTracker("", "consumer"));
        Assert.Throws<ArgumentException>(() => new InboxConsumerStatusTracker("amqp", new string('x', 129)));
        Assert.Throws<ArgumentException>(() => new InboxConsumerStatusTracker("amqp\n", "consumer"));
    }

    [Fact]
    public void FailureTypeIsBounded()
    {
        var tracker = new InboxConsumerStatusTracker("amqp", "consumer");
        Assert.Throws<ArgumentException>(() => tracker.RecordFailure(new string('x', 129)));
        Assert.Throws<ArgumentException>(() => tracker.RecordFailure("line\nbreak"));
    }
}
