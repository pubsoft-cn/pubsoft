using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace PubSoft.Analyzer.Tests;

/// <summary>TDD harness for <see cref="PubSoft.ConsumerAnalyzers.ServicePairingAnalyzer"/>.</summary>
public sealed class ServicePairingAnalyzerTests
{
    private const string Extensions = """
        using PubSoft.Registration;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.AspNetCore.Builder;

        public sealed class MyService { }
        public sealed class OtherService { }

        public static class FeatureExtensions
        {
            [RegistersServices(typeof(MyService))]
            public static IServiceCollection AddMyFeature(this IServiceCollection s) => s;

            [RequiresServices(typeof(MyService))]
            public static IApplicationBuilder UseMyFeature(this IApplicationBuilder a) => a;

            [RequiresServices(typeof(MyService), typeof(OtherService))]
            public static IApplicationBuilder UseTwoDeps(this IApplicationBuilder a) => a;
        }
        """;

    private static readonly ImmutableArray<MetadataReference> Refs =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Where(path => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
        .Concat(
        [
            MetadataReference.CreateFromFile(typeof(PubSoft.Registration.RequiresServicesAttribute).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Microsoft.AspNetCore.Builder.IApplicationBuilder).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions).Assembly.Location),
        ])
        .ToImmutableArray();

    private static ImmutableArray<Diagnostic> Run(string code)
    {
        var trees = ImmutableArray.Create(
            CSharpSyntaxTree.ParseText(Extensions, new CSharpParseOptions(LanguageVersion.Preview)),
            CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Preview)));
        var compilation = CSharpCompilation.Create("T", trees, Refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, "test snippet does not compile: " + string.Join("; ", errors.Select(e => e.GetMessage()).Take(5)));
        return compilation
            .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new PubSoft.ConsumerAnalyzers.ServicePairingAnalyzer()))
            .GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
    }

    private static ImmutableArray<Diagnostic> Pairings(string code)
        => Run(code).Where(d => d.Id == "PUBSOFT039").ToImmutableArray();

    [Fact]
    public void UseWithMatchingAdd_IsNotFlagged()
        => Assert.Empty(Pairings("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            class C { void M(IServiceCollection s, IApplicationBuilder a) { s.AddMyFeature(); a.UseMyFeature(); } }
            """));

    [Fact]
    public void UseWithoutAnyRegistration_IsFlagged()
        => Assert.Single(Pairings("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            class C { void M(IServiceCollection s, IApplicationBuilder a) { a.UseMyFeature(); } }
            """));

    [Fact]
    public void DirectGenericAddScoped_SatisfiesRequirement()
        => Assert.Empty(Pairings("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            class C { void M(IServiceCollection s, IApplicationBuilder a) { s.AddScoped<MyService>(); a.UseMyFeature(); } }
            """));

    [Fact]
    public void DirectTypeofAddScoped_SatisfiesRequirement()
        => Assert.Empty(Pairings("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            class C { void M(IServiceCollection s, IApplicationBuilder a) { s.AddScoped(typeof(MyService)); a.UseMyFeature(); } }
            """));

    [Fact]
    public void PartialRegistration_FlagsOnlyTheMissingType()
    {
        var diagnostics = Pairings("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            class C { void M(IServiceCollection s, IApplicationBuilder a) { s.AddMyFeature(); a.UseTwoDeps(); } }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Contains("OtherService", diagnostic.GetMessage());
    }
}
