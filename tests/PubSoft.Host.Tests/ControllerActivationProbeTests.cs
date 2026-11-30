using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.AspNetCore;
using PubSoft.DependencyInjection;
using Xunit;

namespace PubSoft.Host.Tests;

/// <summary>Controller activation probe coverage.</summary>
public sealed class ControllerActivationProbeTests
{
    [Fact]
    public void ProbePassesWhenControllerDependenciesAreRegistered()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IProbeDependency, ProbeDependency>();
        services.AddControllers().AddApplicationPart(typeof(FirstProbeController).Assembly);
        services.AddPubSoftControllerActivationCheck();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        RunRegisteredChecks(provider, scope.ServiceProvider);
    }

    [Fact]
    public void ProbeFailsWhenControllerDependencyIsMissing()
    {
        var services = new ServiceCollection();
        services.AddControllers().AddApplicationPart(typeof(FirstProbeController).Assembly);
        services.AddPubSoftControllerActivationCheck();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var ex = Assert.Throws<InvalidOperationException>(() => RunRegisteredChecks(provider, scope.ServiceProvider));
        Assert.Contains("Controller activation probe failed", ex.Message);
    }

    [Fact]
    public void ProbeIsANoOpWithoutMvc()
    {
        var services = new ServiceCollection();
        services.AddPubSoftControllerActivationCheck();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        RunRegisteredChecks(provider, scope.ServiceProvider);
    }

    private static void RunRegisteredChecks(IServiceProvider provider, IServiceProvider scoped)
    {
        foreach (var check in provider.GetServices<StartupCheck>())
        {
            check.Check(scoped);
        }
    }

}

public interface IProbeDependency;

public sealed class ProbeDependency : IProbeDependency;

public sealed class FirstProbeController : ControllerBase
{
    public FirstProbeController(IProbeDependency dependency) { }
}

public sealed class SecondProbeController : ControllerBase
{
    public SecondProbeController(IProbeDependency dependency) { }
}
