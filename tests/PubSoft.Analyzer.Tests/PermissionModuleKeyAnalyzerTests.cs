using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace PubSoft.Analyzer.Tests;

/// <summary>TDD harness for <see cref="PubSoft.ConsumerAnalyzers.PermissionModuleKeyAnalyzer"/>.</summary>
public sealed class PermissionModuleKeyAnalyzerTests
{
    private const string Stubs = """
        namespace PubSoft.Authorization
        {
            public enum PermissionFlags : byte { None = 0, Query = 1, Create = 2, Modify = 4, Delete = 8 }

            [System.AttributeUsage(System.AttributeTargets.All, AllowMultiple = true)]
            public sealed class RequirePermissionAttribute : System.Attribute
            {
                public RequirePermissionAttribute(string moduleKey, PermissionFlags flags, string clientCode = "") { }
            }

            public sealed record PermissionDefinition
            {
                public required string ModuleKey { get; init; }
                public required PermissionFlags Flags { get; init; }
                public required string DisplayName { get; init; }
            }
        }
        """;

    private static readonly ImmutableArray<MetadataReference> Refs =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Where(path => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
        .ToImmutableArray();

    private static ImmutableArray<Diagnostic> Run(string code)
    {
        var trees = ImmutableArray.Create(
            CSharpSyntaxTree.ParseText(Stubs, new CSharpParseOptions(LanguageVersion.Preview)),
            CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Preview)));
        var compilation = CSharpCompilation.Create("T", trees, Refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, "test snippet does not compile: " + string.Join("; ", errors.Select(e => e.GetMessage()).Take(5)));
        return compilation
            .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new PubSoft.ConsumerAnalyzers.PermissionModuleKeyAnalyzer()))
            .GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
    }

    private static ImmutableArray<Diagnostic> Keys(string code)
        => Run(code).Where(d => d.Id == "PUBSOFT066").ToImmutableArray();

    private const string Definitions = """
        using PubSoft.Authorization;
        static class AppPermissions
        {
            static PermissionDefinition[] GetDefinitions() =>
            [
                new PermissionDefinition { ModuleKey = "items", Flags = PermissionFlags.Query, DisplayName = "Items" },
                new PermissionDefinition { ModuleKey = "orders", Flags = PermissionFlags.Query, DisplayName = "Orders" },
            ];
        }
        """;

    [Fact]
    public void RequiredKeyDefinedInCompilation_IsNotFlagged()
        => Assert.Empty(Keys(Definitions + """
            class Endpoints
            {
                static object Require() => new RequirePermissionAttribute("items", PermissionFlags.Query);
            }
            """));

    [Fact]
    public void RequiredKeyMisspelled_IsFlagged()
        => Assert.Single(Keys(Definitions + """
            class Endpoints
            {
                static object Require() => new RequirePermissionAttribute("itmes", PermissionFlags.Query);
            }
            """));

    [Fact]
    public void NoDefinitionsInCompilation_IsNotFlagged()
        => Assert.Empty(Keys("""
            using PubSoft.Authorization;
            class Endpoints
            {
                static object Require() => new RequirePermissionAttribute("items", PermissionFlags.Query);
            }
            """));

    [Fact]
    public void ConstantKeyReferences_AreResolvedOnBothSides()
        => Assert.Single(Keys("""
            using PubSoft.Authorization;
            static class Keys
            {
                public const string Items = "items";
            }
            static class AppPermissions
            {
                static PermissionDefinition[] GetDefinitions() =>
                [
                    new PermissionDefinition { ModuleKey = Keys.Items, Flags = PermissionFlags.Query, DisplayName = "Items" },
                ];
            }
            class Endpoints
            {
                static object Require() => new RequirePermissionAttribute(Keys.Items + "-suffix", PermissionFlags.Query);
            }
            """));

    [Fact]
    public void MvcAttributeUsage_Misspelled_IsFlagged()
        => Assert.Single(Keys(Definitions + """
            [RequirePermission("ordes", PermissionFlags.Delete)]
            class Controller { }
            """));

    [Fact]
    public void MvcAttributeUsage_MatchingKey_IsNotFlagged()
        => Assert.Empty(Keys(Definitions + """
            [RequirePermission("orders", PermissionFlags.Query)]
            class Controller { }
            """));

    [Fact]
    public void DynamicKey_IsNeverFlagged()
        => Assert.Empty(Keys(Definitions + """
            class Endpoints
            {
                static object Require(string module) => new RequirePermissionAttribute(module, PermissionFlags.Query);
            }
            """));

    [Fact]
    public void MultipleRequirements_OnlyUndefinedOnesFlagged()
    {
        var diagnostics = Keys(Definitions + """
            class Endpoints
            {
                static object RequireA() => new RequirePermissionAttribute("items", PermissionFlags.Query);
                static object RequireB() => new RequirePermissionAttribute("itmems", PermissionFlags.Query);
                static object RequireC() => new RequirePermissionAttribute("orders", PermissionFlags.Query);
                static object RequireD() => new RequirePermissionAttribute("ordres", PermissionFlags.Query);
            }
            """);
        Assert.Equal(2, diagnostics.Length);
    }
}
