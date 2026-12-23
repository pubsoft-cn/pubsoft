using System.Text.RegularExpressions;
using Xunit;

namespace PubSoft.Architecture.Tests;

/// <summary>
/// Namespace coherence gate: a public type's namespace must be discoverable from the package
/// that ships it — the package-name namespace, a sub-namespace of it, or one of the two
/// consumer-implicit namespaces reserved for composition extensions. Virtual namespaces
/// matching no package (the retired PubSoft.OAuth / PubSoft.Registration pattern) forced
/// consumers to memorize undocumented using mappings; this gate prevents their return.
/// </summary>
public sealed class NamespaceCoherenceTests
{
    private static readonly string[] _implicitNamespaces =
    [
        "Microsoft.Extensions.DependencyInjection",
        "Microsoft.AspNetCore.Builder",
    ];

    /// <summary>
    /// Documented family-sharing exemptions: Edge.Core carries the shared primitives of the
    /// Edge family (envelope, signer, subcodes) consumed by both the gateway and the client,
    /// so its types live in the family namespace rather than the package-name namespace.
    /// </summary>
    private static readonly Dictionary<string, string[]> _familyExemptions = new()
    {
        ["PubSoft.Edge.Core"] = ["PubSoft.Edge"],
    };

    [Fact]
    public void Types_LiveInPackageNameOrImplicitNamespaces()
    {
        var failures = new List<string>();
        var scannedFiles = 0;

        foreach (var file in SourceFiles())
        {
            var content = File.ReadAllText(file);
            var namespaceMatch = Regex.Match(content, @"^namespace\s+([\w.]+)\s*;", RegexOptions.Multiline);
            if (!namespaceMatch.Success)
                continue;
            var ns = namespaceMatch.Groups[1].Value;
            var package = PackageOf(file);
            if (package is null)
                continue;
            scannedFiles++;

            if (ns == package || ns.StartsWith(package + ".", StringComparison.Ordinal))
                continue;
            if (_implicitNamespaces.Contains(ns))
                continue;
            if (_familyExemptions.TryGetValue(package, out var family) && family.Contains(ns))
                continue;

            failures.Add($"{Relativize(file)}: namespace '{ns}' is neither the package namespace '{package}' (or a sub-namespace) nor a consumer-implicit namespace — undiscoverable using mappings are how the retired virtual-namespace debt started.");
        }

        // A scan that scans nothing is a broken scan, not a passing gate.
        Assert.True(scannedFiles > 500, $"Only {scannedFiles} source files scanned — the scan is broken.");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void Scanner_DetectsAVirtualNamespace()
    {
        // Positive control: a type squatting in a namespace no package owns must be caught.
        const string sample = "namespace PubSoft.NoSuchPackage;";
        var ns = Regex.Match(sample, @"^namespace\s+([\w.]+)\s*;", RegexOptions.Multiline).Groups[1].Value;
        Assert.Equal("PubSoft.NoSuchPackage", ns);
        Assert.DoesNotContain(ns, _implicitNamespaces);
    }

    private static string? PackageOf(string path)
    {
        var parts = path.Split(Path.DirectorySeparatorChar);
        var srcIndex = Array.IndexOf(parts, "src");
        if (srcIndex < 0 || srcIndex + 2 >= parts.Length)
            return null;
        var candidate = parts[srcIndex + 2];
        return candidate.StartsWith("PubSoft.", StringComparison.Ordinal) ? candidate : null;
    }

    private static IEnumerable<string> SourceFiles()
    {
        var srcRoot = Path.Combine(Workspace.RepoRoot, "src");
        return Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories)
            .Where(static path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
    }

    private static string Relativize(string path)
        => Path.GetRelativePath(Workspace.RepoRoot, path);
}
