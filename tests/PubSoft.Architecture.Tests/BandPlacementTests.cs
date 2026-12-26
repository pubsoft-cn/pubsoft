using Xunit;

namespace PubSoft.Architecture.Tests;

/// <summary>
/// Band-placement gates for the layering order documented in design-principles: beneath the host
/// composition layer the framework is two bands, not a stack. Capability packages carry
/// technology-agnostic contracts and machinery; integration packages carry every
/// technology-specific implementation (EF Core, Redis, AMQP/MQTT, ASP.NET Core, HTTP client
/// wiring). Capability packages never reference integration packages or infrastructure
/// dependencies — that is what keeps abstractions consumable without dragging providers in.
/// </summary>
public sealed class BandPlacementTests
{
    /// <summary>Technology-agnostic capability packages: contracts plus machinery, free of infrastructure.</summary>
    private static readonly HashSet<string> _capabilityBand = new(StringComparer.Ordinal)
    {
        "PubSoft.Auditing",
        "PubSoft.Authentication",
        "PubSoft.Authentication.Jwt",
        "PubSoft.Authorization",
        "PubSoft.Caching",
        "PubSoft.ClientCapabilities",
        "PubSoft.Messaging",
        "PubSoft.Messaging.Outbox",
        "PubSoft.Modularity",
        "PubSoft.Monitoring",
        "PubSoft.Notifications",
        "PubSoft.Outbound",
        "PubSoft.Scheduling",
        "PubSoft.Security",
        "PubSoft.Tokens",
    };

    /// <summary>Technology-bound integration packages. Membership is informational today; the constraining rules apply to the capability band.</summary>
    private static readonly HashSet<string> _integrationBand = new(StringComparer.Ordinal)
    {
        "PubSoft.AspNetCore",
        "PubSoft.AspNetCore.Docs",
        "PubSoft.Auditing.AspNetCore",
        "PubSoft.Auditing.Outbox",
        "PubSoft.Authentication.Jwt.AspNetCore",
        "PubSoft.Authentication.OAuthProviders",
        "PubSoft.Caching.Redis",
        "PubSoft.ClientCapabilities.AspNetCore",
        "PubSoft.ClientCapabilities.EntityFrameworkCore",
        "PubSoft.Edge",
        "PubSoft.Edge.Client",
        "PubSoft.Edge.Core",
        "PubSoft.EntityFrameworkCore",
        "PubSoft.Auditing.EntityFrameworkCore",
        "PubSoft.Messaging.Amqp",
        "PubSoft.Messaging.Outbox.EntityFrameworkCore",
        "PubSoft.Messaging.Mqtt",
        "PubSoft.Monitoring.OpenTelemetry",
        "PubSoft.Monitoring.Scheduling",
        "PubSoft.Resilience.Http",
        "PubSoft.Scheduling.EntityFrameworkCore",
        "PubSoft.Scheduling.Http",
        "PubSoft.Security.EntityFrameworkCore",
        "PubSoft.Security.Redis",
        "PubSoft.Testing",
    };

    /// <summary>Infrastructure dependency families a capability package must never take, beyond the core list.</summary>
    private static readonly string[] _capabilityForbiddenPackagePrefixes =
    [
        "Microsoft.AspNetCore",
        "Microsoft.EntityFrameworkCore",
        "StackExchange.Redis",
        "RabbitMQ",
        "MQTTnet",
        "MySql",
        "Npgsql",
        "Oracle",
    ];

    /// <summary>
    /// Transitional exemptions for violations already present when the gate was introduced. Each entry is
    /// tied to its removal wave; the self-cleaning test below fails when an exempted reference disappears,
    /// so a fixed violation cannot leave a stale exemption behind.
    /// </summary>
    private static readonly HashSet<string> _projectReferenceExemptions = new(StringComparer.Ordinal)
    {
        // Residual design decision pending: webhook channels consume resilient HTTP, which is
        // integration-band. Resolution options are channel extraction or a resilience placement
        // decision - tracked in design-principles layering section.
        "PubSoft.Notifications->PubSoft.Resilience.Http",
    };

    /// <summary>Transitional infrastructure-package exemptions, keyed as 'project|package-prefix'.</summary>
    private static readonly HashSet<string> _infrastructureExemptions = new(StringComparer.Ordinal)
    {
        // Residual: PermissionModuleDiscovery reads MVC controller metadata. Candidate for a future
        // split into an AspNetCore integration package.
        "PubSoft.Authorization|Microsoft.AspNetCore",
    };

    [Fact]
    public void CapabilityProjects_DoNotReferenceIntegrationProjects()
    {
        var failures = new List<string>();

        foreach (var project in CapabilityProjects())
        {
            foreach (var reference in project.ProjectReferences)
            {
                var targetName = Path.GetFileNameWithoutExtension(reference);
                if (!_integrationBand.Contains(targetName))
                    continue;

                var key = $"{project.PackageId}->{targetName}";
                if (_projectReferenceExemptions.Contains(key))
                    continue;

                failures.Add($"'{project.PackageId}' (capability band) references integration-band project '{targetName}' — capability packages must stay technology-agnostic; move the coupling behind a contract or into an integration package.");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void CapabilityProjects_DoNotReferenceInfrastructurePackagesOrFrameworks()
    {
        var failures = new List<string>();

        foreach (var project in CapabilityProjects())
        {
            foreach (var reference in project.PackageReferences.Where(static r => !r.IsPrivate))
            {
                var prefix = _capabilityForbiddenPackagePrefixes.FirstOrDefault(p => reference.Id.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                if (prefix is null)
                    continue;

                if (_infrastructureExemptions.Contains($"{project.PackageId}|{prefix}"))
                    continue;

                failures.Add($"'{project.PackageId}' (capability band) references infrastructure package '{reference.Id}' — technology-specific implementations belong in integration-band packages.");
            }

            foreach (var framework in project.FrameworkReferences)
            {
                if (!framework.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (_infrastructureExemptions.Contains($"{project.PackageId}|Microsoft.AspNetCore"))
                    continue;

                failures.Add($"'{project.PackageId}' (capability band) uses framework reference '{framework}' — ASP.NET Core coupling belongs in integration-band packages.");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void EverySourceProject_IsClassifiedIntoABand()
    {
        var failures = new List<string>();

        foreach (var project in Workspace.SourceProjects)
        {
            if (project.Layer == "core")
                continue;

            if (!_capabilityBand.Contains(project.PackageId) && !_integrationBand.Contains(project.PackageId))
                failures.Add($"'{project.PackageId}' ({project.Layer}) is not classified in BandPlacementTests — adding a package requires a conscious band decision.");
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void Exemptions_AreStillNeeded()
    {
        var failures = new List<string>();
        var projects = Workspace.SourceProjects.ToDictionary(static p => p.PackageId, StringComparer.Ordinal);

        foreach (var exemption in _projectReferenceExemptions)
        {
            var parts = exemption.Split("->", StringSplitOptions.None);
            if (!projects.TryGetValue(parts[0], out var project))
            {
                failures.Add($"Exemption '{exemption}': project '{parts[0]}' no longer exists — remove the stale exemption.");
                continue;
            }

            var stillPresent = project.ProjectReferences.Any(r => string.Equals(Path.GetFileNameWithoutExtension(r), parts[1], StringComparison.Ordinal));
            if (!stillPresent)
                failures.Add($"Exemption '{exemption}' is no longer needed — the reference is gone, so remove the exemption entry.");
        }

        foreach (var exemption in _infrastructureExemptions)
        {
            var parts = exemption.Split('|');
            if (!projects.TryGetValue(parts[0], out var project))
            {
                failures.Add($"Exemption '{exemption}': project '{parts[0]}' no longer exists — remove the stale exemption.");
                continue;
            }

            var stillPresent = project.PackageReferences.Any(r => r.Id.StartsWith(parts[1], StringComparison.OrdinalIgnoreCase))
                || project.FrameworkReferences.Any(f => f.StartsWith(parts[1], StringComparison.OrdinalIgnoreCase));
            if (!stillPresent)
                failures.Add($"Exemption '{exemption}' is no longer needed — the dependency is gone, so remove the exemption entry.");
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static IEnumerable<Workspace.SourceProject> CapabilityProjects()
        => Workspace.SourceProjects.Where(p => _capabilityBand.Contains(p.PackageId));
}
