using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using Xunit;

namespace PubSoft.Core.Tests;

/// <summary>Alias-only IIdGenerator bridge: concrete SnowflakeIdGenerator registrations are reused
/// by the audit and outbox consumers, nothing is ever created or guessed, and a missing
/// registration fails with assembly guidance rather than a bare service-resolution error.</summary>
public sealed class IdGeneratorAliasWaveTests
{
    private sealed class Tenant : ITenantContext { public long? TenantId => null; }
    private sealed class Ctx(DbContextOptions<Ctx> o) : PubSoftDbContext(o, new Tenant());

    private sealed class HostProvidedGenerator : IIdGenerator
    {
        public long NextId() => 42;
    }

    // ── audit persistence registration ──

    [Fact]
    public void AuditRegistrationAliasesConcreteSnowflakeToTheInterface()
    {
        var services = new ServiceCollection();
        var concrete = new SnowflakeIdGenerator(3);
        services.AddSingleton(concrete);
        services.AddPubSoftEfCoreAuditPersistence<Ctx>();

        using var provider = services.BuildServiceProvider();
        var resolved = provider.GetRequiredService<IIdGenerator>();
        Assert.Same(concrete, resolved);
    }

    [Fact]
    public void AuditRegistrationNeverCreatesOrGuessesAGenerator()
    {
        var services = new ServiceCollection();
        services.AddPubSoftEfCoreAuditPersistence<Ctx>();

        using var provider = services.BuildServiceProvider();
        var exception = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IIdGenerator>());
        Assert.Contains("AddPubSoftIdGenerator", exception.Message);
    }

    [Fact]
    public void AuditRegistrationHonorsAHostProvidedInterfaceRegistration()
    {
        var services = new ServiceCollection();
        var hostGenerator = new HostProvidedGenerator();
        services.AddSingleton<IIdGenerator>(hostGenerator);
        services.AddSingleton(new SnowflakeIdGenerator(3));
        services.AddPubSoftEfCoreAuditPersistence<Ctx>();

        using var provider = services.BuildServiceProvider();
        Assert.Same(hostGenerator, provider.GetRequiredService<IIdGenerator>());
    }

    [Fact]
    public void AuditRegistrationLaterHostInterfaceRegistrationWins()
    {
        var services = new ServiceCollection();
        var hostGenerator = new HostProvidedGenerator();
        services.AddPubSoftEfCoreAuditPersistence<Ctx>();
        services.AddSingleton<IIdGenerator>(hostGenerator);

        using var provider = services.BuildServiceProvider();
        Assert.Same(hostGenerator, provider.GetRequiredService<IIdGenerator>());
    }

    // ── outbox registration ──

    [Fact]
    public void OutboxRegistrationAliasesConcreteSnowflakeToTheInterface()
    {
        var services = new ServiceCollection();
        var concrete = new SnowflakeIdGenerator(5);
        services.AddSingleton(concrete);
        services.AddPubSoftOutbox<Ctx>();

        using var provider = services.BuildServiceProvider();
        Assert.Same(concrete, provider.GetRequiredService<IIdGenerator>());
    }

    [Fact]
    public void OutboxRegistrationNeverCreatesOrGuessesAGenerator()
    {
        var services = new ServiceCollection();
        services.AddPubSoftOutbox<Ctx>();

        using var provider = services.BuildServiceProvider();
        var exception = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IIdGenerator>());
        Assert.Contains("AddPubSoftIdGenerator", exception.Message);
    }

    [Fact]
    public void AddPubSoftIdGeneratorResolvesBothShapesToOneInstance()
    {
        // The canonical one-liner: concrete and interface share the singleton, so business code
        // and framework consumers mint from one generator - no sequence collisions across shapes.
        var services = new ServiceCollection();
        services.AddPubSoftIdGenerator(7);

        using var provider = services.BuildServiceProvider();
        Assert.Same(
            provider.GetRequiredService<SnowflakeIdGenerator>(),
            provider.GetRequiredService<IIdGenerator>());
    }
}
