using Microsoft.Extensions.DependencyInjection;
using PubSoft.AspNetCore;
using Xunit;

namespace PubSoft.Host.Tests;

/// <summary>
/// Probe mechanics coverage: happy-path JIT of real implementations, multi-registration
/// fan-out, empty registrations, and generic-method skipping. The actual MissingMethodException
/// surfacing is intrinsic to forced JIT (RuntimeHelpers.PrepareMethod) and cannot be
/// manufactured inside a single compilation unit - it is exercised by the mixed-matrix
/// integration scenario instead.
/// </summary>
public sealed class BinaryIntegrityProbeTests
{
    [Fact]
    public void ProbePassesForHealthyImplementations()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ICriticalContract, HealthyPublisher>();
        using var provider = services.BuildServiceProvider();

        provider.ProbeBinaryIntegrity(typeof(ICriticalContract));
    }

    [Fact]
    public void ProbeCoversEveryRegistrationOfTheServiceType()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ICriticalContract, HealthyPublisher>();
        services.AddSingleton<ICriticalContract, SecondHealthyPublisher>();
        using var provider = services.BuildServiceProvider();

        provider.ProbeBinaryIntegrity(typeof(ICriticalContract));
    }

    [Fact]
    public void ProbeWithNoRegistrationsIsANoOp()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();

        provider.ProbeBinaryIntegrity(typeof(ICriticalContract));
    }

    [Fact]
    public void ProbeSkipsOpenGenericMethodsWithoutCrashing()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IGenericContract, GenericImplementation>();
        using var provider = services.BuildServiceProvider();

        provider.ProbeBinaryIntegrity(typeof(IGenericContract));
    }

    [Fact]
    public void ProbeRejectsNullArguments()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();

        Assert.Throws<ArgumentNullException>(() => BinaryIntegrityProbe.Probe(null!, typeof(ICriticalContract)));
    }

    [Fact]
    public void ProbeRejectsNonInterfaceTargets()
    {
        var services = new ServiceCollection();
        using var provider = services.BuildServiceProvider();

        Assert.Throws<ArgumentException>(() => provider.ProbeBinaryIntegrity(typeof(HealthyPublisher)));
    }

    private sealed class HealthyPublisher : ICriticalContract
    {
        public long Publish(string eventType) => 1L;
    }

    private sealed class SecondHealthyPublisher : ICriticalContract
    {
        public long Publish(string eventType) => 2L;
    }
}

public interface ICriticalContract
{
    long Publish(string eventType);
}

public interface IGenericContract
{
    T Echo<T>(T value);
}

public sealed class GenericImplementation : IGenericContract
{
    public T Echo<T>(T value) => value;
}
