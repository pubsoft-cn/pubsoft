namespace PubSoft.Edge;


/// <summary>
/// Rate counter.
/// </summary>
internal sealed class EdgeRateCounter
{
    public int Count;
    public DateTime ResetAt { get; set; }
    public object Gate { get; } = new();
    public LinkedList<EdgeRateQueueWaiter> Queue { get; } = new();
    public int QueuedCount => Queue.Count;

    public bool IsExceeded(int limit) => Count >= limit;

    public EdgeRateCounter Increment() => new() { Count = Count + 1, ResetAt = ResetAt };
}


internal sealed class EdgeRateQueueWaiter
{
    public TaskCompletionSource<object?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public LinkedListNode<EdgeRateQueueWaiter>? Node { get; set; }
    public bool Queued { get; set; }
}
