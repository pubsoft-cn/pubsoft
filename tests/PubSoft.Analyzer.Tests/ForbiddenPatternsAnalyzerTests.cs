using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace PubSoft.Analyzer.Tests;

public sealed class ForbiddenPatternsAnalyzerTests
{
    private static ImmutableArray<Diagnostic> Run(
        string code,
        string path,
        string? strict = null,
        string? lenient = null,
        TestAdditionalText? additionalFile = null)
    {
        var values = new Dictionary<string, string>();
        if (strict is not null) values["build_property.PUBSOFT_FORBIDDEN_PATTERNS"] = strict;
        if (lenient is not null) values["build_property.PUBSOFT_FORBIDDEN_PATTERNS_EXCLUDING_TESTS"] = lenient;
        var provider = new TestAnalyzerConfigOptionsProvider(new TestAnalyzerConfigOptions(values));
        var tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Preview), path: path);
        var compilation = CSharpCompilation.Create("T", [tree],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var additionalFiles = additionalFile is null
            ? ImmutableArray<AdditionalText>.Empty
            : ImmutableArray.Create<AdditionalText>(additionalFile);
        var analyzerOptions = new AnalyzerOptions(additionalFiles, provider);
        return compilation.WithAnalyzers(
                ImmutableArray.Create<DiagnosticAnalyzer>(new PubSoft.Analyzers.ForbiddenPatternsAnalyzer()),
                new CompilationWithAnalyzersOptions(analyzerOptions, null, true, false, false))
            .GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public void ExcludingTestsPattern_IsFlagged_OutsideTests()
        => Assert.Single(Run("// forbidden-token\nclass C { }", "/repo/src/Foo.cs", lenient: "forbidden-token"));

    [Fact]
    public void ExcludingTestsPattern_IsSkipped_UnderTests()
        => Assert.Empty(Run("// forbidden-token\nclass C { }", "/repo/tests/Foo.cs", lenient: "forbidden-token"));

    [Fact]
    public void StrictPattern_IsStillFlagged_UnderTests()
        => Assert.Single(Run("// forbidden-token\nclass C { }", "/repo/tests/Foo.cs", strict: "forbidden-token"));

    [Fact]
    public void ExcludingTestsPattern_IsSkipped_UnderWindowsTestsPath()
        => Assert.Empty(Run("// forbidden-token\nclass C { }", "C:\\repo\\tests\\Foo.cs", lenient: "forbidden-token"));

    [Fact]
    public void ExemptionOnSameLine_SuppressesDiagnostic()
        => Assert.Empty(Run("// forbidden-token pubsoft:exempt PUBSOFT002 \"documentation example\"\nclass C { }", "/repo/src/Foo.cs", strict: "forbidden-token"));

    [Fact]
    public void NoConfiguredPatterns_IsNoOp()
        => Assert.Empty(Run("// forbidden-token\nclass C { }", "/repo/src/Foo.cs"));

    [Fact]
    public void AdditionalFiles_AreScanned()
        => Assert.Single(Run(
            "class C { }",
            "/repo/src/Foo.cs",
            strict: "forbidden-token",
            additionalFile: new TestAdditionalText("/repo/src/appsettings.json", "{ \"value\": \"forbidden-token\" }")));

    [Fact]
    public void AdditionalFilesUnderTests_SkipLenientPattern()
        => Assert.Empty(Run(
            "class C { }",
            "/repo/src/Foo.cs",
            lenient: "forbidden-token",
            additionalFile: new TestAdditionalText("/repo/tests/appsettings.json", "{ \"value\": \"forbidden-token\" }")));

    private sealed class TestAdditionalText(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default)
            => SourceText.From(text);
    }

    private sealed class TestAnalyzerConfigOptionsProvider(AnalyzerConfigOptions globalOptions) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = globalOptions;
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;
    }

    private sealed class TestAnalyzerConfigOptions(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value)
        {
            var found = values.TryGetValue(key, out var foundValue);
            value = foundValue ?? string.Empty;
            return found;
        }
    }
}
