using Xunit;

namespace PubSoft.Architecture.Tests;

/// <summary>
/// Dependency-direction gates for the documented layering: core is pure algorithm/contract and never
/// depends on ASP.NET Core, EF Core, or Redis; host is the top composition layer that nothing ships upward into.
/// </summary>
public sealed class DependencyDirectionTests
{
    /// <summary>Infrastructure dependency families the core layer must never take (AGENTS.md: core is free of ASP.NET/EF/Redis).</summary>
    private static readonly string[] _coreForbiddenPackagePrefixes =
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

    [Fact]
    public void CoreProjects_ReferenceOnlyProjectsWithinCore()
    {
        var failures = new List<string>();

        foreach (var project in Workspace.SourceProjects.Where(static p => p.Layer == "core"))
        {
            foreach (var reference in project.ProjectReferences)
            {
                var targetLayer = Workspace.LayerOf(reference);
                if (targetLayer != "core")
                    failures.Add($"'{project.PackageId}' (core) references '{Workspace.LayerOf(reference)}/{Path.GetFileNameWithoutExtension(reference)}' — core projects must stay within the core layer.");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void CoreProjects_DoNotReferenceInfrastructurePackagesOrFrameworks()
    {
        var failures = new List<string>();

        foreach (var project in Workspace.SourceProjects.Where(static p => p.Layer == "core"))
        {
            // PrivateAssets=all references (analyzers, build tooling) never enter the shipped dependency graph.
            foreach (var reference in project.PackageReferences.Where(static r => !r.IsPrivate))
            {
                if (_coreForbiddenPackagePrefixes.Any(prefix => reference.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    failures.Add($"'{project.PackageId}' (core) references infrastructure package '{reference.Id}'.");
            }

            foreach (var framework in project.FrameworkReferences)
            {
                if (!string.Equals(framework, "Microsoft.NETCore.App", StringComparison.Ordinal))
                    failures.Add($"'{project.PackageId}' (core) uses framework reference '{framework}' — core targets the shared runtime only.");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void NonHostProjects_DoNotReferenceHostProjects()
    {
        var failures = new List<string>();

        foreach (var project in Workspace.SourceProjects.Where(static p => p.Layer != "host"))
        {
            foreach (var reference in project.ProjectReferences)
            {
                if (Workspace.LayerOf(reference) == "host")
                    failures.Add($"'{project.PackageId}' ({project.Layer}) references 'host/{Path.GetFileNameWithoutExtension(reference)}' — the host layer composes everything above it; nothing ships upward into it.");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void WorkspaceScan_IsNotEmpty()
    {
        // A scan that discovers nothing is a broken scan, not a passing gate.
        Assert.True(Workspace.SourceProjects.Count >= 30, $"Only {Workspace.SourceProjects.Count} source projects discovered — the workspace scan is broken.");
        Assert.Contains(Workspace.SourceProjects, static p => p.Layer == "core");
        Assert.Contains(Workspace.SourceProjects, static p => p.Layer == "host");
    }
}
