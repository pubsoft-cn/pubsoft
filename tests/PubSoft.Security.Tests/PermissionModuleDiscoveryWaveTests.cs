using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PubSoft.Authorization;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class PermissionModuleDiscoveryWaveTests
{
    private sealed class FakeActions(params ControllerActionDescriptor[] actions) : IActionDescriptorCollectionProvider
    {
        public ActionDescriptorCollection ActionDescriptors { get; } = new(actions, 1);
    }

    private sealed class FakeProvider(
        string[] keys,
        byte? availableFlags = null,
        int? sortOrder = null) : IPermissionModuleProvider
    {
        public IReadOnlyCollection<string> All => keys;
        public string GetDisplayName(string moduleKey) => $"display-{moduleKey}";
        public string? GetDescription(string moduleKey) => $"description-{moduleKey}";
        public int? GetSortOrder(string moduleKey) => sortOrder;
        public byte? GetAvailableFlags(string moduleKey) => availableFlags;
    }

    private static ControllerActionDescriptor Descriptor(string route, params object[] metadata)
        => new()
        {
            AttributeRouteInfo = new AttributeRouteInfo { Template = route },
            EndpointMetadata = metadata.ToList(),
        };

    private static PermissionModuleDiscovery Discovery(
        IActionDescriptorCollectionProvider actions,
        IEnumerable<IPermissionModuleProvider>? providers = null,
        PermissionModuleDiscoveryOptions? options = null)
        => new(actions, providers ?? [], options is null ? null : Options.Create(options));

    [Fact]
    public void DiscoveryUsesUpstreamAttributesWithoutCustomResolvers()
    {
        var actions = new FakeActions(Descriptor(
            "api/kms/items",
            new PermissionModuleAttribute("kms")
            {
                DisplayName = "Key management",
                Description = "Keys",
                SortOrder = 4,
            },
            new RequirePermissionAttribute("kms", PermissionFlags.Query | PermissionFlags.Modify),
            new RequireCustomPermissionAttribute("kms", "export")));

        var module = Assert.Single(Discovery(actions, [new FakeProvider(["kms"], availableFlags: 1)]).Scan());

        Assert.Equal("kms", module.ModuleKey);
        Assert.Equal(string.Empty, module.ClientCode);
        Assert.Equal("Key management", module.DisplayName);
        Assert.Equal("Keys", module.Description);
        Assert.Equal(4, module.SortOrder);
        Assert.Equal(
            (byte)((byte)(PermissionFlags.Query | PermissionFlags.Modify | PermissionFlags.Custom) | 1),
            module.AvailableFlags);
        Assert.Equal(["export"], module.CustomPermissions);
        Assert.Equal(["GET /api/kms/items"], module.ApiPaths);
    }

    [Fact]
    public void DiscoveryMergesRequirementBitsIntoProviderAvailableFlags()
    {
        var actions = new FakeActions(Descriptor(
            "api/kms/item",
            new RequirePermissionAttribute("kms", PermissionFlags.Query),
            new RequirePermissionAttribute("kms", PermissionFlags.Modify)));

        var module = Assert.Single(Discovery(actions,
            [new FakeProvider(["kms"], availableFlags: (byte)PermissionFlags.Delete)]).Scan());

        Assert.Equal(
            (byte)(PermissionFlags.Query | PermissionFlags.Modify | PermissionFlags.Delete),
            module.AvailableFlags);
    }

    [Fact]
    public async Task DiscoveryReadsControllerLevelUpstreamAttributesFromRealMvcMetadata()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddControllers().AddApplicationPart(typeof(PermissionDiscoveryProbeController).Assembly);
        await using var app = builder.Build();

        var actions = app.Services.GetRequiredService<IActionDescriptorCollectionProvider>();
        var module = Discovery(actions).Scan().Single(module => module.ModuleKey == "probe_module");

        Assert.Equal("probe-client", module.ClientCode);
        Assert.Equal("Probe module", module.DisplayName);
        Assert.Equal("Probe description", module.Description);
        Assert.Equal(8, module.SortOrder);
        Assert.Equal(["probe.export"], module.CustomPermissions);
        Assert.Equal(["GET /api/probe"], module.ApiPaths);
    }

    [Fact]
    public void RequirementAttributeClientPrecedenceDoesNotInvokeClientCodeResolver()
    {
        var invocations = 0;
        var actions = new FakeActions(Descriptor(
            "api/kms/item",
            new RequirePermissionAttribute("kms", PermissionFlags.Query, "client-a")));
        var options = new PermissionModuleDiscoveryOptions
        {
            ClientCodeResolver = _ =>
            {
                invocations++;
                return "resolver-client";
            },
        };
        var module = Assert.Single(Discovery(actions, options: options).Scan());

        Assert.Equal("client-a", module.ClientCode);
        Assert.Equal(0, invocations);
    }

    [Fact]
    public void PinClientCodeDoesNotLeakIntoUnrelatedCustomResolverModule()
    {
        var actions = new FakeActions(Descriptor(
            "api/custom/item",
            new PermissionModuleAttribute("pinned", "client-a")));
        var options = new PermissionModuleDiscoveryOptions
        {
            ModuleKeyResolver = _ => "custom",
        };
        var module = Assert.Single(Discovery(actions, options: options).Scan());

        Assert.Equal("custom", module.ModuleKey);
        Assert.Equal(string.Empty, module.ClientCode);
    }

    [Fact]
    public void ClientCodeResolverAppliesToCustomModuleAndRouteResolution()
    {
        var options = new PermissionModuleDiscoveryOptions
        {
            ModuleKeyResolver = _ => "custom_module",
            ClientCodeResolver = _ => "client-z",
        };
        var actions = new FakeActions(Descriptor("api/custom/item"));

        var module = Assert.Single(Discovery(actions, options: options).Scan());
        Assert.Equal("custom_module", module.ModuleKey);
        Assert.Equal("client-z", module.ClientCode);
    }

    [Fact]
    public void DiscoveryKeepsClientSpecificModulesSeparate()
    {
        var actions = new FakeActions(Descriptor(
            "api/multi/item",
            new RequirePermissionAttribute("kms", PermissionFlags.Query, "client-a"),
            new RequireCustomPermissionAttribute("kms", "export", "client-a"),
            new RequirePermissionAttribute("order", PermissionFlags.Modify, "client-b")));

        var modules = Discovery(actions).Scan();

        Assert.Equal(2, modules.Count);
        var kms = Assert.Single(modules, module => module.ModuleKey == "kms");
        Assert.Equal("client-a", kms.ClientCode);
        Assert.Equal(["export"], kms.CustomPermissions);
        var order = Assert.Single(modules, module => module.ModuleKey == "order");
        Assert.Equal("client-b", order.ClientCode);
        Assert.Equal(kms.ApiPaths, order.ApiPaths);
    }

    [Fact]
    public void DiscoveryPrefersActionPinWhenControllerAndActionPinsAreBothPresent()
    {
        // MVC endpoint metadata is controller-first/action-last; the discovery default preserves
        // action-level override semantics by taking the last upstream pin.
        var actions = new FakeActions(Descriptor(
            "api/pinned/item",
            new PermissionModuleAttribute("controller_module"),
            new PermissionModuleAttribute("action_module")));

        var module = Assert.Single(Discovery(actions).Scan());
        Assert.Equal("action_module", module.ModuleKey);
    }

    [Fact]
    public void DiscoveryRouteFallbackUsesLongestSegmentBoundedPrefix()
    {
        var options = new PermissionModuleDiscoveryOptions();
        options.RouteModuleMap["api"] = "root";
        options.RouteModuleMap["api/admin"] = "admin";
        var actions = new FakeActions(
            Descriptor("api/admin/users"),
            Descriptor("apiary/users"));

        var module = Assert.Single(Discovery(actions, options: options).Scan());
        Assert.Equal("admin", module.ModuleKey);
        Assert.Equal(["GET /api/admin/users"], module.ApiPaths);
    }

    [Fact]
    public void ProviderBackstopStaysInSharedClientNamespaceBesideClientSpecificRows()
    {
        var actions = new FakeActions(Descriptor(
            "api/kms/item",
            new RequirePermissionAttribute("kms", PermissionFlags.Query, "client-a")));

        var modules = Discovery(actions, [new FakeProvider(["kms"])]).Scan();
        Assert.Equal(2, modules.Count);
        Assert.Contains(modules, module => module.ModuleKey == "kms" && module.ClientCode == string.Empty);
        Assert.Contains(modules, module => module.ModuleKey == "kms" && module.ClientCode == "client-a");
    }

    [Fact]
    public void DiscoveredModuleAndRegistrationContextValidateClientCode()
    {
        Assert.Throws<ArgumentException>(() => new DiscoveredPermissionModule
        {
            ModuleKey = "kms",
            DisplayName = "KMS",
            ClientCode = " bad",
        });
        Assert.Throws<ArgumentException>(() => new PermissionModuleRegistrationContext
        {
            Modules = [],
            ClientCode = new string('x', 65),
        });
    }

    private sealed class RegistrationRecord(string sink, string clientCode, string[] moduleKeys)
    {
        public string Sink { get; } = sink;
        public string ClientCode { get; } = clientCode;
        public string[] ModuleKeys { get; } = moduleKeys;
    }

    private sealed class RecordingState
    {
        public List<RegistrationRecord> Records { get; } = [];
    }

    private sealed class ContextSink(RecordingState state, string name) : IPermissionModuleRegistrationSink
    {
        public Task RegisterAsync(IReadOnlyList<DiscoveredPermissionModule> modules, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("legacy overload should not be used by the auto-registrar");

        public Task RegisterAsync(PermissionModuleRegistrationContext context, CancellationToken cancellationToken = default)
        {
            state.Records.Add(new RegistrationRecord(
                name,
                context.ClientCode,
                context.Modules.Select(module => module.ModuleKey).ToArray()));
            return Task.CompletedTask;
        }
    }

    private sealed class LegacySink(RecordingState state, string name) : IPermissionModuleRegistrationSink
    {
        public Task RegisterAsync(IReadOnlyList<DiscoveredPermissionModule> modules, CancellationToken cancellationToken = default)
        {
            state.Records.Add(new RegistrationRecord(
                name,
                "<legacy>",
                modules.Select(module => module.ModuleKey).ToArray()));
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingSink : IPermissionModuleRegistrationSink
    {
        public Task RegisterAsync(IReadOnlyList<DiscoveredPermissionModule> modules, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("sink failed");
    }

    private static ServiceCollection CreateRegistrarServices(IActionDescriptorCollectionProvider actions, RecordingState state)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(actions);
        services.AddSingleton(state);
        services.AddPermissionModuleDiscovery();
        return services;
    }

    private static async Task StartRegisteredRegistrarAsync(ServiceProvider provider)
    {
        var registrar = provider.GetServices<IHostedService>().OfType<PermissionModuleAutoRegistrar>().Single();
        await registrar.StartAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AutoRegistrarResolvesScopedSinkAndBatchesByClientCode()
    {
        var actions = new FakeActions(
            Descriptor("api/a", new RequirePermissionAttribute("kms", PermissionFlags.Query, "client-a")),
            Descriptor("api/b", new RequirePermissionAttribute("order", PermissionFlags.Query, "client-b")),
            Descriptor("api/shared", new PermissionModuleAttribute("shared")));
        var state = new RecordingState();
        var services = CreateRegistrarServices(actions, state);
        services.AddScoped<IPermissionModuleRegistrationSink>(_ => new ContextSink(state, "scoped"));
        services.AddPermissionModuleAutoRegistration();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        await StartRegisteredRegistrarAsync(provider);

        Assert.Equal(3, state.Records.Count);
        Assert.Equal(
            [string.Empty, "client-a", "client-b"],
            state.Records.Select(record => record.ClientCode).OrderBy(code => code, StringComparer.Ordinal).ToArray());
        Assert.All(state.Records, record => Assert.Equal("scoped", record.Sink));
    }

    [Fact]
    public async Task AutoRegistrarFansOutToEverySinkByDefault()
    {
        var actions = new FakeActions(Descriptor("api/a", new PermissionModuleAttribute("shared")));
        var state = new RecordingState();
        var services = CreateRegistrarServices(actions, state);
        services.AddScoped<IPermissionModuleRegistrationSink>(_ => new ContextSink(state, "first"));
        services.AddScoped<IPermissionModuleRegistrationSink>(_ => new ContextSink(state, "second"));
        services.AddPermissionModuleAutoRegistration();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        await StartRegisteredRegistrarAsync(provider);

        Assert.Equal(["first", "second"], state.Records.Select(record => record.Sink).ToArray());
    }

    [Fact]
    public async Task AutoRegistrarFirstSinkResolutionIsExplicitCompatibilityMode()
    {
        var actions = new FakeActions(Descriptor("api/a", new PermissionModuleAttribute("shared")));
        var state = new RecordingState();
        var services = CreateRegistrarServices(actions, state);
        services.AddScoped<IPermissionModuleRegistrationSink>(_ => new ContextSink(state, "first"));
        services.AddScoped<IPermissionModuleRegistrationSink>(_ => new ContextSink(state, "second"));
        services.AddPermissionModuleAutoRegistration(options =>
            options.SinkResolution = PermissionModuleRegistrationSinkResolution.First);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        await StartRegisteredRegistrarAsync(provider);

        var record = Assert.Single(state.Records);
        Assert.Equal("first", record.Sink);
    }

    [Fact]
    public async Task AutoRegistrarAdaptsLegacySinksThroughDefaultInterfaceOverload()
    {
        var actions = new FakeActions(Descriptor(
            "api/a",
            new PermissionModuleAttribute("kms")));
        var state = new RecordingState();
        var services = CreateRegistrarServices(actions, state);
        services.AddScoped<IPermissionModuleRegistrationSink>(_ => new LegacySink(state, "legacy"));
        services.AddPermissionModuleAutoRegistration();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        await StartRegisteredRegistrarAsync(provider);

        var record = Assert.Single(state.Records);
        Assert.Equal("legacy", record.Sink);
        Assert.Equal(["kms"], record.ModuleKeys);
    }

    [Fact]
    public async Task LegacySinkFailsClosedForClientScopedBatches()
    {
        var actions = new FakeActions(Descriptor(
            "api/a",
            new RequirePermissionAttribute("kms", PermissionFlags.Query, "client-a")));
        var state = new RecordingState();
        var services = CreateRegistrarServices(actions, state);
        services.AddScoped<IPermissionModuleRegistrationSink>(_ => new LegacySink(state, "legacy"));
        services.AddPermissionModuleAutoRegistration();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var registrar = provider.GetServices<IHostedService>().OfType<PermissionModuleAutoRegistrar>().Single();
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => registrar.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains("client-aware registration overload", exception.Message, StringComparison.Ordinal);
        Assert.Empty(state.Records);
    }

    [Fact]
    public async Task AutoRegistrarInvokesSinkOnceForAnEmptyScan()
    {
        var actions = new FakeActions();
        var state = new RecordingState();
        var services = CreateRegistrarServices(actions, state);
        services.AddScoped<IPermissionModuleRegistrationSink>(_ => new ContextSink(state, "scoped"));
        services.AddPermissionModuleAutoRegistration();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        await StartRegisteredRegistrarAsync(provider);

        var record = Assert.Single(state.Records);
        Assert.Empty(record.ModuleKeys);
        Assert.Equal(string.Empty, record.ClientCode);
    }

    [Fact]
    public async Task AutoRegistrarAttemptsRemainingSinksBeforeSurfacingFailure()
    {
        var actions = new FakeActions(Descriptor("api/a", new PermissionModuleAttribute("shared")));
        var state = new RecordingState();
        var services = CreateRegistrarServices(actions, state);
        services.AddScoped<IPermissionModuleRegistrationSink, ThrowingSink>();
        services.AddScoped<IPermissionModuleRegistrationSink>(_ => new ContextSink(state, "second"));
        services.AddPermissionModuleAutoRegistration();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var registrar = provider.GetServices<IHostedService>().OfType<PermissionModuleAutoRegistrar>().Single();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => registrar.StartAsync(TestContext.Current.CancellationToken));

        var record = Assert.Single(state.Records);
        Assert.Equal("second", record.Sink);
    }

    [Fact]
    public async Task AutoRegistrarWithoutSinkFailsClosedByDefault()
    {
        var actions = new FakeActions(Descriptor("api/a", new PermissionModuleAttribute("shared")));
        var services = CreateRegistrarServices(actions, new RecordingState());
        services.AddPermissionModuleAutoRegistration();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var registrar = provider.GetServices<IHostedService>().OfType<PermissionModuleAutoRegistrar>().Single();
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => registrar.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains("IPermissionModuleRegistrationSink", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AutoRegistrarFailureIsFailClosedByDefault()
    {
        var actions = new FakeActions(Descriptor("api/a", new PermissionModuleAttribute("shared")));
        var state = new RecordingState();
        var services = CreateRegistrarServices(actions, state);
        services.AddScoped<IPermissionModuleRegistrationSink, ThrowingSink>();
        services.AddPermissionModuleAutoRegistration();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var registrar = provider.GetServices<IHostedService>().OfType<PermissionModuleAutoRegistrar>().Single();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => registrar.StartAsync(TestContext.Current.CancellationToken));
        Assert.Equal("sink failed", ex.Message);
    }

    [Fact]
    public async Task AutoRegistrarWarnModeContinuesAfterFailure()
    {
        var actions = new FakeActions(Descriptor("api/a", new PermissionModuleAttribute("shared")));
        var state = new RecordingState();
        var services = CreateRegistrarServices(actions, state);
        services.AddScoped<IPermissionModuleRegistrationSink, ThrowingSink>();
        services.AddPermissionModuleAutoRegistration(options =>
            options.FailureMode = PermissionModuleRegistrationFailureMode.Warn);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        await StartRegisteredRegistrarAsync(provider);
    }

    [Fact]
    public async Task InvalidAutoRegistrationOptionsFailRegardlessOfFailureMode()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IActionDescriptorCollectionProvider>(new FakeActions());
        services.AddPermissionModuleDiscovery();
        services.AddSingleton<IPermissionModuleRegistrationSink>(
            new LegacySink(new RecordingState(), "legacy"));
        services.AddPermissionModuleAutoRegistration(options =>
            options.FailureMode = (PermissionModuleRegistrationFailureMode)999);
        using var provider = services.BuildServiceProvider();
        var hostedService = provider.GetServices<IHostedService>()
            .OfType<PermissionModuleAutoRegistrar>()
            .Single();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => hostedService.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains("failure mode", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LegacyConstructorKeepsTheSameFailClosedDefaults()
    {
        var actions = new FakeActions(Descriptor("api/a", new PermissionModuleAttribute("shared")));
        var discovery = Discovery(actions);
        var state = new RecordingState();
        var registrar = new PermissionModuleAutoRegistrar(
            discovery,
            [new ThrowingSink(), new LegacySink(state, "legacy")],
            NullLogger<PermissionModuleAutoRegistrar>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => registrar.StartAsync(TestContext.Current.CancellationToken));
        var record = Assert.Single(state.Records);
        Assert.Equal("legacy", record.Sink);
    }

    private sealed class DuplicateProvider : IPermissionDefinitionProvider
    {
        public IReadOnlyList<PermissionDefinition> GetDefinitions() =>
        [
            new() { ModuleKey = "kms", Flags = PermissionFlags.Query, DisplayName = "Read" },
            new() { ModuleKey = "kms", Flags = PermissionFlags.Query, DisplayName = "Read duplicate" },
        ];
    }

    [Fact]
    public async Task PermissionDefinitionStartupCheckForcesDuplicateDefinitionsToFailAtStartup()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_ => new PermissionDefinitionRegistry([new DuplicateProvider()]));
        services.AddPubSoftPermissionDefinitionStartupCheck();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        var validator = provider.GetServices<IHostedService>().Single();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => validator.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains("Duplicate permission definition", ex.Message);
    }

    [Fact]
    public async Task PermissionDefinitionStartupCheckPassesWhenRegistryResolves()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_ => new PermissionDefinitionRegistry([]));
        services.AddPubSoftPermissionDefinitionStartupCheck();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        var validator = provider.GetServices<IHostedService>().Single();

        await validator.StartAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task PermissionDefinitionStartupCheckFailsClosedWhenRegistryIsMissing()
    {
        var services = new ServiceCollection();
        services.AddPubSoftPermissionDefinitionStartupCheck();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        var validator = provider.GetServices<IHostedService>().Single();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => validator.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains("PermissionDefinitionRegistry", ex.Message);
    }
}

[PermissionModule("probe_module", "probe-client", DisplayName = "Probe module", Description = "Probe description", SortOrder = 8)]
[RequirePermission("probe_module", PermissionFlags.Query, "probe-client")]
public sealed class PermissionDiscoveryProbeController : ControllerBase
{
    [HttpGet("api/probe")]
    [RequireCustomPermission("probe_module", "probe.export", "probe-client")]
    public IActionResult Get() => Ok();
}
