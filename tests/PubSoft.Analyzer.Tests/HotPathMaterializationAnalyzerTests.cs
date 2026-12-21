using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace PubSoft.Analyzer.Tests;

/// <summary>TDD harness for <see cref="PubSoft.Analyzers.HotPathMaterializationAnalyzer"/>.</summary>
public sealed class HotPathMaterializationAnalyzerTests
{
    private static ImmutableArray<Diagnostic> Run(string code)
    {
        var tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Preview));
        var compilation = CSharpCompilation.Create("T", [tree],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        return compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new PubSoft.Analyzers.HotPathMaterializationAnalyzer()))
            .GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public void WhereToArrayInLookupStore_IsFlagged()
        => Assert.Single(Run("""
            using System.Linq;
            class PermissionStore {
                private readonly string[] _items = [];
                public string[] Get(string prefix) => _items.Where(x => x.StartsWith(prefix)).ToArray();
            }
            """));

    [Fact]
    public void SelectToListInLookupRepository_IsFlagged()
        => Assert.Single(Run("""
            using System.Linq;
            class EndpointRepository {
                private readonly string[] _items = [];
                public object Get() => _items.Select(x => x.Length).ToList();
            }
            """));

    [Fact]
    public void ArrayAsReadOnlyAroundFilter_IsFlagged()
        => Assert.Single(Run("""
            using System;
            using System.Linq;
            class RouteCatalog {
                private readonly string[] _items = [];
                public object Get() => Array.AsReadOnly(_items.Where(x => x.Length > 0).ToArray());
            }
            """));

    [Fact]
    public void ConstructorSnapshot_IsNotFlagged()
        => Assert.Empty(Run("""
            using System.Linq;
            class PermissionStore {
                private readonly string[] _items;
                public PermissionStore(string[] items) { _items = items.Where(x => x.Length > 0).ToArray(); }
            }
            """));

    [Fact]
    public void NonLookupType_IsNotFlagged()
        => Assert.Empty(Run("""
            using System.Linq;
            class PermissionService {
                private readonly string[] _items = [];
                public string[] Get(string prefix) => _items.Where(x => x.StartsWith(prefix)).ToArray();
            }
            """));

    [Fact]
    public void BoundedCostMethod_IsNotFlagged()
        => Assert.Empty(Run("""
            using System.Linq;
            class PermissionStore {
                private readonly string[] _items = [];
                [PubSoft.Core.BoundedCost("bounded by the two-item seed list")]
                public string[] Get(string prefix) => _items.Where(x => x.StartsWith(prefix)).ToArray();
            }
            """));

    [Fact]
    public void ExemptionComment_IsNotFlagged()
        => Assert.Empty(Run("""
            using System.Linq;
            class PermissionStore {
                private readonly string[] _items = [];
                public string[] Get(string prefix) => _items.Where(x => x.StartsWith(prefix)).ToArray(); // pubsoft:exempt PUBSOFT003 "bounded seed data"
            }
            """));

    [Fact]
    public void LocalFunctionInsideLookupType_IsFlagged()
        => Assert.Single(Run("""
            using System.Linq;
            class PermissionStore {
                private readonly string[] _items = [];
                public object Get() { string[] Local() => _items.Where(x => x.Length > 0).ToArray(); return Local(); }
            }
            """));

    [Fact]
    public void NestedLocalFunction_IsReportedOnce()
        => Assert.Single(Run("""
            using System.Linq;
            class PermissionStore {
                private readonly string[] _items = [];
                public object Get() {
                    string[] Outer() { string[] Inner() => _items.Where(x => x.Length > 0).ToArray(); return Inner(); }
                    return Outer();
                }
            }
            """));
}
