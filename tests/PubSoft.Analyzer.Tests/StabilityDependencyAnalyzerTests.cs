using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace PubSoft.Analyzer.Tests;

/// <summary>TDD harness for <see cref="PubSoft.Analyzers.StabilityDependencyAnalyzer"/>.</summary>
public sealed class StabilityDependencyAnalyzerTests
{
    private const string TieringSources = """
        namespace PubSoft.Core
        {
            public enum ApiStability { Stable = 0, Preview = 1, Experimental = 2 }

            [System.AttributeUsage(System.AttributeTargets.All, Inherited = false, AllowMultiple = false)]
            public sealed class ApiLevelAttribute : System.Attribute
            {
                public ApiLevelAttribute(ApiStability stability, string since) { Stability = stability; Since = since; }
                public ApiStability Stability { get; }
                public string Since { get; }
                public string ScheduledStable { get; init; }
            }
        }
        """;

    private static ImmutableArray<Diagnostic> Run(string code)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var trees = new[]
        {
            CSharpSyntaxTree.ParseText(TieringSources, parseOptions),
            CSharpSyntaxTree.ParseText(code, parseOptions),
        };
        var compilation = CSharpCompilation.Create("T", trees,
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        return compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new PubSoft.Analyzers.StabilityDependencyAnalyzer()))
            .GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public void StableTypeExposingUnratedPubSoftParameter_IsFlagged()
        => Assert.Single(Run("""
            namespace PubSoft.Caching
            {
                public class UnratedHelper { }

                [PubSoft.Core.ApiLevel(PubSoft.Core.ApiStability.Stable, "1.0")]
                public class StableCache
                {
                    public void Store(UnratedHelper helper) { }
                }
            }
            """));

    [Fact]
    public void StableTypeExposingPreviewReturnType_IsFlagged()
        => Assert.Single(Run("""
            namespace PubSoft.Caching
            {
                [PubSoft.Core.ApiLevel(PubSoft.Core.ApiStability.Preview, "1.0")]
                public class PreviewHandle { }

                [PubSoft.Core.ApiLevel(PubSoft.Core.ApiStability.Stable, "1.0")]
                public class StableCache
                {
                    public PreviewHandle Acquire() => null;
                }
            }
            """));

    [Fact]
    public void StableTypeExposingStableType_IsClean()
        => Assert.Empty(Run("""
            namespace PubSoft.Caching
            {
                [PubSoft.Core.ApiLevel(PubSoft.Core.ApiStability.Stable, "1.0")]
                public class StableHandle { }

                [PubSoft.Core.ApiLevel(PubSoft.Core.ApiStability.Stable, "1.0")]
                public class StableCache
                {
                    public StableHandle Acquire() => null;
                }
            }
            """));

    [Fact]
    public void PreviewTypeExposingUnratedType_IsClean()
        => Assert.Empty(Run("""
            namespace PubSoft.Caching
            {
                public class UnratedHelper { }

                [PubSoft.Core.ApiLevel(PubSoft.Core.ApiStability.Preview, "1.0")]
                public class PreviewCache
                {
                    public void Store(UnratedHelper helper) { }
                }
            }
            """));

    [Fact]
    public void StableTypeExposingBclTypes_IsClean()
        => Assert.Empty(Run("""
            namespace PubSoft.Caching
            {
                [PubSoft.Core.ApiLevel(PubSoft.Core.ApiStability.Stable, "1.0")]
                public class StableCache
                {
                    public string Get(string key, System.TimeSpan ttl) => key;
                }
            }
            """));

    [Fact]
    public void StableTypeExposingUnratedGenericArgument_IsFlagged()
        => Assert.Single(Run("""
            namespace PubSoft.Caching
            {
                public class UnratedPayload { }

                [PubSoft.Core.ApiLevel(PubSoft.Core.ApiStability.Stable, "1.0")]
                public class StableCache
                {
                    public System.Collections.Generic.IReadOnlyList<UnratedPayload> All() => null;
                }
            }
            """));

    [Fact]
    public void StableTypeDerivingFromUnratedBase_IsFlagged()
        => Assert.Single(Run("""
            namespace PubSoft.Caching
            {
                public class UnratedBase { }

                [PubSoft.Core.ApiLevel(PubSoft.Core.ApiStability.Stable, "1.0")]
                public class StableCache : UnratedBase
                {
                }
            }
            """));

    [Fact]
    public void NestedTypeInheritsContainingTier()
        => Assert.Single(Run("""
            namespace PubSoft.Caching
            {
                public class UnratedHelper { }

                [PubSoft.Core.ApiLevel(PubSoft.Core.ApiStability.Stable, "1.0")]
                public class StableCache
                {
                    public class Nested
                    {
                        public UnratedHelper Create() => null;
                    }
                }
            }
            """));

    [Fact]
    public void UnratedTypeIsUnconstrained()
        => Assert.Empty(Run("""
            namespace PubSoft.Caching
            {
                public class UnratedHelper { }

                public class UnratedCache
                {
                    public UnratedHelper Create() => null;
                }
            }
            """));
}
