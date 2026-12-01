namespace PubSoft.Events;


/// <summary>
/// Registration-time record of a DI handler. <see cref="Invoker"/> is a compile-time-typed
/// delegate built by <c>AddPubSoftDomainEventHandler&lt;TEvent,THandler&gt;</c>, so dispatch needs no
/// runtime generic closure (<c>MakeGenericType</c>) or <c>MethodInfo.Invoke</c> - the AOT-safe path
/// used when <see cref="DomainEventOptions.RegisteredHandlersOnly"/> is set.
/// </summary>
internal sealed class DomainEventHandlerRegistration
{
    public DomainEventHandlerRegistration(
        Type eventType,
        Func<IServiceProvider, IDomainEvent, CancellationToken, Task> invoker)
    {
        EventType = eventType;
        Invoker = invoker;
    }

    public Type EventType { get; }

    public Func<IServiceProvider, IDomainEvent, CancellationToken, Task> Invoker { get; }
}
