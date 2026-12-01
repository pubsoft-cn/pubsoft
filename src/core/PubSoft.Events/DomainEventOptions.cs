namespace PubSoft.Events;


/// <summary>Options for the event dispatch channel.</summary>
public sealed class DomainEventOptions
{
    /// <summary>Bounded publish-channel capacity (1-100000); producers wait when full.</summary>
    public int Capacity { get; set; } = 1_000;

    /// <summary>
    /// When true, DI handler dispatch resolves only handlers registered through
    /// <c>AddPubSoftDomainEventHandler&lt;TEvent,THandler&gt;</c> - a reflection-free path that is Native AOT
    /// and trimming safe (handler invocation is a compile-time-typed delegate, not
    /// <c>MakeGenericType</c>/<c>MethodInfo.Invoke</c>). Raw <c>AddScoped&lt;IDomainEventHandler&lt;T&gt;,H&gt;</c>
    /// service registrations are NOT discovered in this mode. Leave false on JIT hosts that
    /// register handlers directly with the container.
    /// </summary>
    public bool RegisteredHandlersOnly { get; set; }

    internal int ValidateAndGetCapacity()
    {
        if (Capacity is < 1 or > 100_000)
            throw new ArgumentOutOfRangeException(nameof(Capacity), "Event capacity must be between 1 and 100000.");
        return Capacity;
    }
}
