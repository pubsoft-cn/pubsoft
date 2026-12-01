using Microsoft.Extensions.DependencyInjection;
using PubSoft.Events;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class EventsWaveTests
{
    private sealed class ProbeEvent : DomainEvent
    {
        public string Tag { get; init; } = "";
    }

    // Audit repro: value-type events blew up under Native AOT even with zero DI handlers because
    // dispatch always ran MakeGenericType + GetServices on the closed handler type.
    private struct ProbeStructEvent : IDomainEvent
    {
        public DateTimeOffset OccurredOn { get; init; }
        public int Tag { get; init; }
    }

    private sealed class RecordingStructHandler : IDomainEventHandler<ProbeStructEvent>
    {
        public static int Hits;
        public static int LastTag;

        public Task HandleAsync(ProbeStructEvent @event, CancellationToken cancellationToken = default)
        {
            Hits++;
            LastTag = @event.Tag;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingRefHandler : IDomainEventHandler<ProbeEvent>
    {
        public static int Hits;

        public Task HandleAsync(ProbeEvent @event, CancellationToken cancellationToken = default)
        {
            Hits++;
            return Task.CompletedTask;
        }
    }

    private static IServiceScopeFactory Sp() => new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

    [Fact]
    public void DomainEventStampsOccurredOn()
    {
        var e = new ProbeEvent();
        Assert.NotEqual(default, e.OccurredOn);
        Assert.True(e.OccurredOn <= DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task DispatchAsyncInvokesRegisteredHandler()
    {
        using var d = new DomainEventDispatcher(Sp());
        var hits = 0;
        d.RegisterHandler<ProbeEvent>((e, _) => { hits++; return Task.CompletedTask; });
        await d.DispatchAsync(new ProbeEvent { Tag = "x" }, TestContext.Current.CancellationToken);
        Assert.Equal(1, hits);
    }

    [Fact]
    public async Task UnregisteredEventTypeIsNoOp()
    {
        using var d = new DomainEventDispatcher(Sp());
        await d.DispatchAsync(new ProbeEvent(), TestContext.Current.CancellationToken); // no handler — must not throw
    }

    [Fact]
    public async Task PublishAsyncEnqueuesForBackgroundDrain()
    {
        using var d = new DomainEventDispatcher(Sp());
        await d.PublishAsync(new ProbeEvent { Tag = "q" }, TestContext.Current.CancellationToken); // enqueues without throwing
    }

    [Fact]
    public void OptionsCapacityDefault()
        => Assert.Equal(1_000, new DomainEventOptions().Capacity);

    [Fact]
    public async Task RegisteredHandlersOnlyDispatchesValueTypeEventWithoutReflectionPath()
    {
        RecordingStructHandler.Hits = 0;
        RecordingStructHandler.LastTag = 0;
        var services = new ServiceCollection();
        services.AddPubSoftEvents(options => options.RegisteredHandlersOnly = true);
        services.AddPubSoftDomainEventHandler<ProbeStructEvent, RecordingStructHandler>();
        var provider = services.BuildServiceProvider();

        var dispatcher = provider.GetRequiredService<IDomainEventDispatcher>();
        await dispatcher.DispatchAsync(new ProbeStructEvent { Tag = 7 }, TestContext.Current.CancellationToken);

        Assert.Equal(1, RecordingStructHandler.Hits);
        Assert.Equal(7, RecordingStructHandler.LastTag);
    }

    [Fact]
    public async Task RegisteredHandlersOnlyFallsThroughToManualHandlers()
    {
        var services = new ServiceCollection();
        services.AddPubSoftEvents(options => options.RegisteredHandlersOnly = true);
        var provider = services.BuildServiceProvider();

        var dispatcher = provider.GetRequiredService<DomainEventDispatcher>();
        var hits = 0;
        dispatcher.RegisterHandler<ProbeEvent>((_, _) => { hits++; return Task.CompletedTask; });
        await dispatcher.DispatchAsync(new ProbeEvent(), TestContext.Current.CancellationToken); // no DI handlers - must not throw
        Assert.Equal(1, hits);
    }

    [Fact]
    public async Task RegisteredHandlersOnlyDoesNotDiscoverRawScopedRegistrations()
    {
        RecordingRefHandler.Hits = 0;
        var services = new ServiceCollection();
        services.AddPubSoftEvents(options => options.RegisteredHandlersOnly = true);
        services.AddScoped<RecordingRefHandler>();
        services.AddScoped<IDomainEventHandler<ProbeEvent>, RecordingRefHandler>();
        var provider = services.BuildServiceProvider();

        var dispatcher = provider.GetRequiredService<IDomainEventDispatcher>();
        await dispatcher.DispatchAsync(new ProbeEvent(), TestContext.Current.CancellationToken);

        Assert.Equal(0, RecordingRefHandler.Hits); // documented boundary: raw registrations are not discovered in this mode
    }

    [Fact]
    public async Task DefaultModeStillDiscoversRawScopedRegistrations()
    {
        RecordingRefHandler.Hits = 0;
        var services = new ServiceCollection();
        services.AddPubSoftEvents();
        services.AddPubSoftDomainEventHandler<ProbeEvent, RecordingRefHandler>();
        var provider = services.BuildServiceProvider();

        var dispatcher = provider.GetRequiredService<IDomainEventDispatcher>();
        await dispatcher.DispatchAsync(new ProbeEvent(), TestContext.Current.CancellationToken);

        Assert.Equal(1, RecordingRefHandler.Hits); // legacy reflection path unchanged for JIT hosts
    }
}
