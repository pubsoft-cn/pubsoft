using System.Text.RegularExpressions;
using Xunit;

namespace PubSoft.Architecture.Tests;

/// <summary>
/// Composition-root placement gate (design-principles: registration extensions live in the consumer's
/// implicit namespaces). Extension methods on service-registration receivers must be declared in
/// Microsoft.Extensions.DependencyInjection; methods on application/endpoint builders in
/// Microsoft.AspNetCore.Builder — otherwise the composition root needs a PubSoft using, and drill
/// evidence shows that gap converts directly into compile friction per adoption.
/// </summary>
public sealed class RegistrationPlacementTests
{
    /// <summary>Receivers whose extension methods belong in Microsoft.Extensions.DependencyInjection.</summary>
    private static readonly string[] _registrationReceivers =
    [
        "IServiceCollection",
        "IMvcBuilder",
        "IHttpClientBuilder",
        "IHealthChecksBuilder",
        "AuthenticationBuilder",
        // IServiceProvider extensions are composition-root resolution helpers; the BCL precedent
        // (ServiceProviderServiceExtensions) places them in the dependency-injection namespace.
        "IServiceProvider",
    ];

    /// <summary>Receivers whose extension methods belong in Microsoft.AspNetCore.Builder.</summary>
    private static readonly string[] _applicationReceivers =
    [
        "IApplicationBuilder",
        "IEndpointRouteBuilder",
        "WebApplication",
        "RouteGroupBuilder",
        "RouteHandlerBuilder",
    ];

    [Fact]
    public void CompositionExtensions_LiveInConsumerImplicitNamespaces()
    {
        var failures = new List<string>();
        var scannedMethods = 0;

        foreach (var file in SourceFiles())
        {
            var content = File.ReadAllText(file);
            var namespaceMatch = Regex.Match(content, @"^namespace\s+([\w.]+)\s*;", RegexOptions.Multiline);
            if (!namespaceMatch.Success)
                continue;
            var ns = namespaceMatch.Groups[1].Value;

            foreach (var receiver in _registrationReceivers)
            {
                foreach (Match method in Regex.Matches(content, @"public\s+static\s+[\w<>\[\],.? ]+?\s+\w+\s*\(\s*this\s+" + receiver + @"\b"))
                {
                    scannedMethods++;
                    if (ns != "Microsoft.Extensions.DependencyInjection")
                        failures.Add($"{Relativize(file)}: extension on {receiver} lives in '{ns}' — registration extensions belong in Microsoft.Extensions.DependencyInjection.");
                }
            }

            foreach (var receiver in _applicationReceivers)
            {
                foreach (Match method in Regex.Matches(content, @"public\s+static\s+[\w<>\[\],.? ]+?\s+\w+\s*\(\s*this\s+" + receiver + @"\b"))
                {
                    scannedMethods++;
                    // Mixed service-and-application aggregators are placed in the dependency-injection
                    // namespace by design: both namespaces are implicitly imported in web projects, and
                    // the composition root experience is dominated by the registration side.
                    if (ns != "Microsoft.AspNetCore.Builder" && ns != "Microsoft.Extensions.DependencyInjection")
                        failures.Add($"{Relativize(file)}: extension on {receiver} lives in '{ns}' — application extensions belong in Microsoft.AspNetCore.Builder (or the DI namespace for mixed aggregators).");
                }
            }
        }

        // A scan that scans nothing is a broken scan, not a passing gate: the migration placed well over a hundred methods.
        Assert.True(scannedMethods > 100, $"Only {scannedMethods} composition extension methods scanned — the scan is broken.");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void Scanner_DetectsAMisplacedExtension()
    {
        // Positive control: the placement regexes must provably match real extension declarations.
        const string sample = """
            namespace PubSoft.ShallNeverExist;

            public static class MisplacedExtensions
            {
                public static IServiceCollection AddWhatever(this IServiceCollection services) => services;
            }
            """;
        var hits = Regex.Matches(sample, @"public\s+static\s+[\w<>\[\],.? ]+?\s+\w+\s*\(\s*this\s+IServiceCollection\b");
        Assert.Single(hits);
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
