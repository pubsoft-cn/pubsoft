using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PubSoft.Authorization;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class PermissionModuleDescriptorTests
{
    private static PermissionModuleDescriptorEntry Entry(
        string moduleKey,
        string clientCode = "demo-app",
        string displayName = "display",
        string? description = null,
        byte availableFlags = 63,
        List<string>? customPermissions = null,
        int sortOrder = 0,
        List<string>? apiPaths = null)
        => new()
        {
            ModuleKey = moduleKey,
            ClientCode = clientCode,
            DisplayName = displayName,
            Description = description,
            AvailableFlags = availableFlags,
            CustomPermissions = customPermissions,
            SortOrder = sortOrder,
            ApiPaths = apiPaths,
        };

    [Fact]
    public void CanonicalHashMatchesTheCrossImplementationReferenceVector()
    {
        // The reference hash was produced by the original dictionary-based canonical algorithm
        // (the implementation the first-generation exporters shipped). The typed source-generated
        // canonical form must stay byte-identical, or hashes computed by different generations of
        // producers and consumers silently diverge.
        var entries = new[]
        {
            Entry("billing", displayName: "Billing 账务", description: "invoices <&>",
                availableFlags: 63, customPermissions: ["export", "audit"], sortOrder: 10,
                apiPaths: ["/api/billing/invoices"]),
            Entry("admin_ops", displayName: "Ops", description: null, availableFlags: 15),
        };

        var canonical = PermissionModuleDescriptorCanonicalizer.Canonicalize(entries);

        Assert.Equal(
            "[{\"moduleKey\":\"admin_ops\",\"clientCode\":\"demo-app\",\"displayName\":\"Ops\",\"description\":null," +
            "\"availableFlags\":15,\"customPermissions\":[],\"sortOrder\":0,\"apiPaths\":[]}," +
            "{\"moduleKey\":\"billing\",\"clientCode\":\"demo-app\",\"displayName\":\"Billing \\u8D26\\u52A1\"," +
            "\"description\":\"invoices \\u003C\\u0026\\u003E\",\"availableFlags\":63," +
            "\"customPermissions\":[\"audit\",\"export\"],\"sortOrder\":10,\"apiPaths\":[\"/api/billing/invoices\"]}]",
            canonical);
        Assert.Equal(
            "sha256:a27b07121cd2e5663633255003cdf74de23526bfeaf381aa9d709ea8bcc5d3ce",
            PermissionModuleDescriptorCanonicalizer.ComputeModulesHash(entries));
    }

    [Fact]
    public void CanonicalHashIsIndependentOfInputOrdering()
    {
        var a = Entry("alpha", customPermissions: ["zeta", "beta"], apiPaths: ["/b", "/a"]);
        var b = Entry("beta");

        var forward = PermissionModuleDescriptorCanonicalizer.ComputeModulesHash([a, b]);
        var shuffled = PermissionModuleDescriptorCanonicalizer.ComputeModulesHash([b, a]);

        Assert.Equal(forward, shuffled);
    }

    [Fact]
    public void CanonicalHashTreatsNullAndEmptyCollectionsAsEquivalent()
    {
        var nullCollections = Entry("alpha", customPermissions: null, apiPaths: null);
        var emptyCollections = Entry("alpha", customPermissions: [], apiPaths: []);

        Assert.Equal(
            PermissionModuleDescriptorCanonicalizer.ComputeModulesHash([nullCollections]),
            PermissionModuleDescriptorCanonicalizer.ComputeModulesHash([emptyCollections]));
    }

    [Fact]
    public void ContentHashChangesWithAnyContentField()
    {
        var baseline = PermissionModuleDescriptorCanonicalizer.ComputeModulesHash([Entry("alpha")]);
        var changedDescription = PermissionModuleDescriptorCanonicalizer.ComputeModulesHash(
            [Entry("alpha", description: "new")]);

        Assert.NotEqual(baseline, changedDescription);
    }

    [Fact]
    public void VerifyContentHashAcceptsUntamperedDocuments()
    {
        var modules = new List<PermissionModuleDescriptorEntry> { Entry("alpha") };
        var document = new PermissionModuleDescriptorDocument
        {
            ContentHash = PermissionModuleDescriptorCanonicalizer.ComputeModulesHash(modules),
            Modules = modules,
        };

        Assert.True(PermissionModuleDescriptorCanonicalizer.VerifyContentHash(document));
    }

    [Fact]
    public void VerifyContentHashDetectsTamperingAndMalformedHeaders()
    {
        var modules = new List<PermissionModuleDescriptorEntry> { Entry("alpha") };
        var document = new PermissionModuleDescriptorDocument
        {
            ContentHash = PermissionModuleDescriptorCanonicalizer.ComputeModulesHash(modules),
            Modules = modules,
        };
        document.Modules[0].DisplayName = "tampered";

        Assert.False(PermissionModuleDescriptorCanonicalizer.VerifyContentHash(document));

        document.ContentHash = "md5:deadbeef";
        Assert.False(PermissionModuleDescriptorCanonicalizer.VerifyContentHash(document));
    }

    private static DiscoveredPermissionModule Discovered(
        string moduleKey,
        string clientCode = "",
        string? displayName = null)
        => new()
        {
            ModuleKey = moduleKey,
            ClientCode = clientCode,
            DisplayName = displayName ?? $"display-{moduleKey}",
            ApiPaths = ["/api/x"],
            CustomPermissions = ["read.all"],
        };

    [Fact]
    public void ProjectionResolvesEmptyClientCodesToTheServiceName()
    {
        var entries = PermissionModuleDescriptorProjection.Project(
            [Discovered("alpha"), Discovered("beta", clientCode: "other-client")], "demo-app");

        Assert.Equal("demo-app", entries[0].ClientCode);
        Assert.Equal("other-client", entries[1].ClientCode);
    }

    [Fact]
    public void ProjectionNormalizesNullCollectionsToEmptyLists()
    {
        var entry = PermissionModuleDescriptorProjection.Project(
            [new DiscoveredPermissionModule
            {
                ModuleKey = "alpha",
                ClientCode = "demo-app",
                DisplayName = "x",
                CustomPermissions = null!,
                ApiPaths = null!,
            }], "demo-app").Single();

        Assert.NotNull(entry.CustomPermissions);
        Assert.NotNull(entry.ApiPaths);
        Assert.Empty(entry.CustomPermissions!);
        Assert.Empty(entry.ApiPaths!);
    }

    [Fact]
    public void ProjectionFailsClosedWhenResolutionIsNeededButNoServiceNameGiven()
    {
        var ex = Assert.Throws<ArgumentException>(
            () => PermissionModuleDescriptorProjection.Project([Discovered("alpha")], null));

        Assert.Contains("ServiceName", ex.Message);
    }

    [Fact]
    public void ProjectionWithoutServiceNameSucceedsWhenNoResolutionIsNeeded()
    {
        var entries = PermissionModuleDescriptorProjection.Project(
            [Discovered("alpha", clientCode: "demo-app")], null);

        Assert.Single(entries);
    }

    [Fact]
    public void RequiresServiceNameIsTrueExactlyWhenSomeModuleHasAnEmptyClientCode()
    {
        Assert.True(PermissionModuleDescriptorProjection.RequiresServiceName([Discovered("alpha")]));
        Assert.False(PermissionModuleDescriptorProjection.RequiresServiceName(
            [Discovered("alpha", clientCode: "demo-app")]));
        Assert.False(PermissionModuleDescriptorProjection.RequiresServiceName([]));
    }

    private sealed class FakeActions(params ControllerActionDescriptor[] actions) : IActionDescriptorCollectionProvider
    {
        public ActionDescriptorCollection ActionDescriptors { get; } = new(actions, 1);
    }

    private static ControllerActionDescriptor Descriptor(string route, params object[] metadata)
        => new()
        {
            AttributeRouteInfo = new AttributeRouteInfo { Template = route },
            EndpointMetadata = metadata.ToList(),
        };

    private sealed class RecordingSink : IPermissionModuleRegistrationSink
    {
        public List<PermissionModuleRegistrationContext> Batches { get; } = new();

        public Task RegisterAsync(IReadOnlyList<DiscoveredPermissionModule> modules, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("legacy overload should not be used by the auto-registrar");

        public Task RegisterAsync(PermissionModuleRegistrationContext context, CancellationToken cancellationToken = default)
        {
            Batches.Add(context);
            return Task.CompletedTask;
        }
    }

    private static async Task<RecordingSink> RunRegistrarAsync(
        PermissionModuleDiscovery discovery,
        string? serviceName,
        bool configureDescriptorOptions = true)
    {
        var sink = new RecordingSink();
        var services = new ServiceCollection();
        services.AddScoped<IPermissionModuleRegistrationSink>(_ => sink);
        var scopeFactory = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

        var registrar = configureDescriptorOptions
            ? new PermissionModuleAutoRegistrar(
                discovery,
                scopeFactory,
                Options.Create(new PermissionModuleAutoRegistrationOptions()),
                NullLogger<PermissionModuleAutoRegistrar>.Instance,
                Options.Create(new PermissionModuleDescriptorOptions { ServiceName = serviceName }))
            : new PermissionModuleAutoRegistrar(
                discovery,
                scopeFactory,
                Options.Create(new PermissionModuleAutoRegistrationOptions()),
                NullLogger<PermissionModuleAutoRegistrar>.Instance);
        await registrar.StartAsync(CancellationToken.None);
        return sink;
    }

    [Fact]
    public async Task AutoRegistrarAttachesTheCanonicalHashToEveryBatch()
    {
        var discovery = new PermissionModuleDiscovery(new FakeActions(
            Descriptor("api/a/items", new RequirePermissionAttribute("alpha", PermissionFlags.Query)),
            Descriptor("api/b/items", new RequirePermissionAttribute("beta", PermissionFlags.Query, "other-client"))), []);

        var sink = await RunRegistrarAsync(discovery, "demo-app");

        Assert.Equal(2, sink.Batches.Count);
        var hashes = sink.Batches.Select(batch => batch.ContentHash).Distinct().ToList();
        var hash = Assert.Single(hashes);
        Assert.NotNull(hash);
        Assert.StartsWith("sha256:", hash);

        var expected = PermissionModuleDescriptorCanonicalizer.ComputeModulesHash(
            PermissionModuleDescriptorProjection.Project(discovery.Scan(), "demo-app"));
        Assert.Equal(expected, hash);
    }

    [Fact]
    public async Task AutoRegistrarHashIsNullWhenResolutionIsImpossible()
    {
        var discovery = new PermissionModuleDiscovery(new FakeActions(
            Descriptor("api/a/items", new RequirePermissionAttribute("alpha", PermissionFlags.Query))), []);

        var sink = await RunRegistrarAsync(discovery, serviceName: null);

        var batch = Assert.Single(sink.Batches);
        Assert.Null(batch.ContentHash);
    }

    [Fact]
    public async Task AutoRegistrarStillComputesHashWithoutServiceNameWhenNoResolutionIsNeeded()
    {
        var discovery = new PermissionModuleDiscovery(new FakeActions(
            Descriptor("api/a/items", new RequirePermissionAttribute("alpha", PermissionFlags.Query, "demo-app"))), []);

        var sink = await RunRegistrarAsync(discovery, serviceName: null);

        var batch = Assert.Single(sink.Batches);
        Assert.NotNull(batch.ContentHash);
    }

    [Fact]
    public async Task LegacyConstructedRegistrarComputesHashWhenNoResolutionIsNeeded()
    {
        var discovery = new PermissionModuleDiscovery(new FakeActions(
            Descriptor("api/a/items", new RequirePermissionAttribute("alpha", PermissionFlags.Query, "demo-app"))), []);

        var sink = await RunRegistrarAsync(discovery, serviceName: null, configureDescriptorOptions: false);

        var batch = Assert.Single(sink.Batches);
        Assert.NotNull(batch.ContentHash);
    }

    [Fact]
    public async Task EmptyScanProducesTheHashOfAnEmptyCanonicalSet()
    {
        var discovery = new PermissionModuleDiscovery(new FakeActions(), []);

        var sink = await RunRegistrarAsync(discovery, serviceName: null);

        var batch = Assert.Single(sink.Batches);
        Assert.Equal(
            PermissionModuleDescriptorCanonicalizer.ComputeModulesHash([]),
            batch.ContentHash);
    }

    [Fact]
    public async Task PushHashMatchesTheExportDocumentHashForTheSameScan()
    {
        // The attestation closure: the push channel hash and the export document hash are computed
        // over the same canonical projection, so a control plane can compare them directly.
        var discovery = new PermissionModuleDiscovery(new FakeActions(
            Descriptor("api/a/items", new RequirePermissionAttribute("alpha", PermissionFlags.Query)),
            Descriptor("api/b/items", new RequireCustomPermissionAttribute("beta", "export", "other-client"))), []);
        const string serviceName = "demo-app";

        var sink = await RunRegistrarAsync(discovery, serviceName);
        var pushHash = sink.Batches.Select(batch => batch.ContentHash).Distinct().Single();

        var entries = PermissionModuleDescriptorProjection.Project(discovery.Scan(), serviceName);
        var documentHash = PermissionModuleDescriptorCanonicalizer.ComputeModulesHash(entries);

        Assert.Equal(documentHash, pushHash);
    }
}
