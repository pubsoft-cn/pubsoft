using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace PubSoft.Analyzer.Tests;

/// <summary>TDD harness for <see cref="PubSoft.ConsumerAnalyzers.DbContextDisciplineAnalyzer"/>.</summary>
public sealed class DbContextDisciplineAnalyzerTests
{
    private const string Stubs = """
        namespace Microsoft.EntityFrameworkCore
        {
            public class DbContextOptions { }
            public class DbContextOptions<T> : DbContextOptions { }
            public class ModelBuilder
            {
                public ModelBuilder Entity<T>() => this;
            }
            public abstract class DbContext
            {
                protected DbContext(DbContextOptions options) { }
                protected virtual void OnModelCreating(ModelBuilder modelBuilder) { }
            }
        }

        namespace PubSoft.Domain
        {
            public interface ITenantContext { }
            public interface IMemberScopeContext { }
        }

        namespace PubSoft.EntityFrameworkCore
        {
            using System;
            using Microsoft.EntityFrameworkCore;
            using Microsoft.Extensions.DependencyInjection;
            using PubSoft.Domain;

            public interface ISaveChangesHook { }

            public abstract class PubSoftDbContext : DbContext
            {
                protected PubSoftDbContext(
                    DbContextOptions options,
                    ITenantContext tenantContext,
                    IMemberScopeContext? memberScopeContext = null,
                    TimeProvider? timeProvider = null,
                    ISaveChangesHook? saveChangesHook = null) : base(options) { }

                protected override void OnModelCreating(ModelBuilder modelBuilder) { }
            }

            public static class AuditPersistenceModelBuilderExtensions
            {
                public static ModelBuilder ConfigurePubSoftAuditPersistence(this ModelBuilder modelBuilder) => modelBuilder;
            }

            public static class AuditPersistenceServiceCollectionExtensions
            {
                public static IServiceCollection AddPubSoftEfCoreAuditPersistence<TDbContext>(this IServiceCollection services) => services;
                public static IServiceCollection AddPubSoftAuditChangeCapture(this IServiceCollection services) => services;
            }
        }
        """;

    private static readonly ImmutableArray<MetadataReference> Refs =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Where(path => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
        .Concat(
        [
            MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location),
        ])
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
            .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new PubSoft.ConsumerAnalyzers.DbContextDisciplineAnalyzer()))
            .GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
    }

    private static ImmutableArray<Diagnostic> Ids(string code, string id)
        => Run(code).Where(d => d.Id == id).ToImmutableArray();

    // Cross-assembly harness: the DbContext lives in a referenced assembly (the complete-form
    // architecture — context in Xxx.EntityFrameworkCore, registration in Xxx.Host). The lib
    // compilation embeds the stubs; the host compilation references the emitted lib in metadata
    // only, so the context symbol arrives without any syntax references.
    private static ImmutableArray<Diagnostic> RunCrossAssembly(string contextCode, string hostCode)
    {
        var libTrees = ImmutableArray.Create(
            CSharpSyntaxTree.ParseText(Stubs, new CSharpParseOptions(LanguageVersion.Preview)),
            CSharpSyntaxTree.ParseText(contextCode, new CSharpParseOptions(LanguageVersion.Preview)));
        var libCompilation = CSharpCompilation.Create("ContextLib", libTrees, Refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        var emit = libCompilation.Emit(image);
        Assert.True(emit.Success, "context lib does not compile: " + string.Join("; ",
            emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.GetMessage()).Take(5)));

        var hostTrees = ImmutableArray.Create(
            CSharpSyntaxTree.ParseText(hostCode, new CSharpParseOptions(LanguageVersion.Preview)));
        var hostRefs = Refs.Add(MetadataReference.CreateFromImage(image.ToArray()));
        var hostCompilation = CSharpCompilation.Create("Host", hostTrees, hostRefs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var errors = hostCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, "host snippet does not compile: " + string.Join("; ", errors.Select(e => e.GetMessage()).Take(5)));
        return hostCompilation
            .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new PubSoft.ConsumerAnalyzers.DbContextDisciplineAnalyzer()))
            .GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
    }

    private const string UsingsAndCapture = """
        using Microsoft.EntityFrameworkCore;
        using Microsoft.Extensions.DependencyInjection;
        using PubSoft.Domain;
        using PubSoft.EntityFrameworkCore;

        static class Wiring
        {
            static void Register(IServiceCollection services)
            {
                services.AddPubSoftAuditChangeCapture();
            }
        }
        """;

    // ── PUBSOFT063 — hook passthrough ──

    [Fact]
    public void HookPassedThrough_WithCaptureRegistered_IsNotFlagged()
        => Assert.Empty(Ids(UsingsAndCapture + """
            class AppDb : PubSoftDbContext
            {
                public AppDb(DbContextOptions<AppDb> options, ITenantContext tenant, ISaveChangesHook? saveChangesHook = null)
                    : base(options, tenant, null, null, saveChangesHook) { }
            }
            """, "PUBSOFT063"));

    [Fact]
    public void HookParameterMissing_WithCaptureRegistered_IsFlagged()
        => Assert.Single(Ids(UsingsAndCapture + """
            class AppDb : PubSoftDbContext
            {
                public AppDb(DbContextOptions<AppDb> options, ITenantContext tenant)
                    : base(options, tenant) { }
            }
            """, "PUBSOFT063"));

    [Fact]
    public void HookParameterDeclaredButNotPassed_IsFlagged()
        => Assert.Single(Ids(UsingsAndCapture + """
            class AppDb : PubSoftDbContext
            {
                public AppDb(DbContextOptions<AppDb> options, ITenantContext tenant, ISaveChangesHook? saveChangesHook = null)
                    : base(options, tenant) { }
            }
            """, "PUBSOFT063"));

    [Fact]
    public void HookMissing_WithoutCaptureRegistration_IsNotFlagged()
        => Assert.Empty(Ids("""
            using Microsoft.EntityFrameworkCore;
            using PubSoft.Domain;
            using PubSoft.EntityFrameworkCore;
            class AppDb : PubSoftDbContext
            {
                public AppDb(DbContextOptions<AppDb> options, ITenantContext tenant)
                    : base(options, tenant) { }
            }
            """, "PUBSOFT063"));

    [Fact]
    public void HookPassedThroughThisChain_IsNotFlagged()
        => Assert.Empty(Ids(UsingsAndCapture + """
            class AppDb : PubSoftDbContext
            {
                public AppDb(DbContextOptions<AppDb> options, ITenantContext tenant)
                    : this(options, tenant, null) { }
                private AppDb(DbContextOptions<AppDb> options, ITenantContext tenant, ISaveChangesHook? hook)
                    : base(options, tenant, null, null, hook) { }
            }
            """, "PUBSOFT063"));

    [Fact]
    public void HookPassedWithNamedArgument_IsNotFlagged()
        => Assert.Empty(Ids(UsingsAndCapture + """
            class AppDb : PubSoftDbContext
            {
                public AppDb(DbContextOptions<AppDb> options, ITenantContext tenant, ISaveChangesHook? hook = null)
                    : base(options, tenant, saveChangesHook: hook) { }
            }
            """, "PUBSOFT063"));

    [Fact]
    public void PrimaryConstructorPassingHook_IsNotFlagged()
        => Assert.Empty(Ids(UsingsAndCapture + """
            class AppDb(DbContextOptions<AppDb> options, ITenantContext tenant, ISaveChangesHook? hook = null)
                : PubSoftDbContext(options, tenant, saveChangesHook: hook)
            {
            }
            """, "PUBSOFT063"));

    [Fact]
    public void PrimaryConstructorMissingHook_IsFlagged()
        => Assert.Single(Ids(UsingsAndCapture + """
            class AppDb(DbContextOptions<AppDb> options, ITenantContext tenant)
                : PubSoftDbContext(options, tenant)
            {
            }
            """, "PUBSOFT063"));

    [Fact]
    public void PrimaryConstructorHookDeclaredButNotPassed_IsFlagged()
        => Assert.Single(Ids(UsingsAndCapture + """
            class AppDb(DbContextOptions<AppDb> options, ITenantContext tenant, ISaveChangesHook? hook = null)
                : PubSoftDbContext(options, tenant)
            {
            }
            """, "PUBSOFT063"));

    [Fact]
    public void PrimaryConstructorPositionalHook_IsNotFlagged()
        => Assert.Empty(Ids(UsingsAndCapture + """
            class AppDb(DbContextOptions<AppDb> options, ITenantContext tenant, ISaveChangesHook? hook = null)
                : PubSoftDbContext(options, tenant, null, null, hook)
            {
            }
            """, "PUBSOFT063"));

    // ── PUBSOFT064 — base OnModelCreating call ──

    [Fact]
    public void OverrideWithBaseCall_IsNotFlagged()
        => Assert.Empty(Ids("""
            using Microsoft.EntityFrameworkCore;
            using PubSoft.Domain;
            using PubSoft.EntityFrameworkCore;
            class AppDb : PubSoftDbContext
            {
                public AppDb(DbContextOptions<AppDb> options, ITenantContext tenant) : base(options, tenant) { }
                protected override void OnModelCreating(ModelBuilder modelBuilder)
                {
                    base.OnModelCreating(modelBuilder);
                    modelBuilder.Entity<int>();
                }
            }
            """, "PUBSOFT064"));

    [Fact]
    public void OverrideWithoutBaseCall_IsFlagged()
        => Assert.Single(Ids("""
            using Microsoft.EntityFrameworkCore;
            using PubSoft.Domain;
            using PubSoft.EntityFrameworkCore;
            class AppDb : PubSoftDbContext
            {
                public AppDb(DbContextOptions<AppDb> options, ITenantContext tenant) : base(options, tenant) { }
                protected override void OnModelCreating(ModelBuilder modelBuilder)
                {
                    modelBuilder.Entity<int>();
                }
            }
            """, "PUBSOFT064"));

    [Fact]
    public void NoOverride_IsNotFlagged()
        => Assert.Empty(Ids("""
            using Microsoft.EntityFrameworkCore;
            using PubSoft.Domain;
            using PubSoft.EntityFrameworkCore;
            class AppDb : PubSoftDbContext
            {
                public AppDb(DbContextOptions<AppDb> options, ITenantContext tenant) : base(options, tenant) { }
            }
            """, "PUBSOFT064"));

    // ── PUBSOFT065 — audit entity mapping ──

    [Fact]
    public void PersistenceRegistered_WithConfigureCall_IsNotFlagged()
        => Assert.Empty(Ids("""
            using Microsoft.EntityFrameworkCore;
            using Microsoft.Extensions.DependencyInjection;
            using PubSoft.Domain;
            using PubSoft.EntityFrameworkCore;
            static class Wiring
            {
                static void Register(IServiceCollection services) => services.AddPubSoftEfCoreAuditPersistence<AppDb>();
            }
            class AppDb : PubSoftDbContext
            {
                public AppDb(DbContextOptions<AppDb> options, ITenantContext tenant) : base(options, tenant) { }
                protected override void OnModelCreating(ModelBuilder modelBuilder)
                {
                    base.OnModelCreating(modelBuilder);
                    modelBuilder.ConfigurePubSoftAuditPersistence();
                }
            }
            """, "PUBSOFT065"));

    [Fact]
    public void PersistenceRegistered_WithoutConfigureCall_IsFlagged()
        => Assert.Single(Ids("""
            using Microsoft.EntityFrameworkCore;
            using Microsoft.Extensions.DependencyInjection;
            using PubSoft.Domain;
            using PubSoft.EntityFrameworkCore;
            static class Wiring
            {
                static void Register(IServiceCollection services) => services.AddPubSoftEfCoreAuditPersistence<AppDb>();
            }
            class AppDb : PubSoftDbContext
            {
                public AppDb(DbContextOptions<AppDb> options, ITenantContext tenant) : base(options, tenant) { }
                protected override void OnModelCreating(ModelBuilder modelBuilder)
                {
                    base.OnModelCreating(modelBuilder);
                }
            }
            """, "PUBSOFT065"));

    [Fact]
    public void PersistenceRegistered_WithoutAnyOverride_IsFlagged()
        => Assert.Single(Ids("""
            using Microsoft.EntityFrameworkCore;
            using Microsoft.Extensions.DependencyInjection;
            using PubSoft.Domain;
            using PubSoft.EntityFrameworkCore;
            static class Wiring
            {
                static void Register(IServiceCollection services) => services.AddPubSoftEfCoreAuditPersistence<AppDb>();
            }
            class AppDb : PubSoftDbContext
            {
                public AppDb(DbContextOptions<AppDb> options, ITenantContext tenant) : base(options, tenant) { }
            }
            """, "PUBSOFT065"));

    [Fact]
    public void PersistenceRegistered_ContextInReferencedAssembly_IsNotFlagged()
    {
        // Complete-form architecture: context lives in Xxx.EntityFrameworkCore with correct
        // configuration; registration happens in Xxx.Host. The host compilation sees the context
        // only as metadata - absence of syntax is not evidence of misconfiguration.
        var diagnostics = RunCrossAssembly(
            """
            using Microsoft.EntityFrameworkCore;
            using PubSoft.Domain;
            using PubSoft.EntityFrameworkCore;
            public class AppDb : PubSoftDbContext
            {
                public AppDb(DbContextOptions<AppDb> options, ITenantContext tenant) : base(options, tenant) { }
                protected override void OnModelCreating(ModelBuilder modelBuilder)
                {
                    base.OnModelCreating(modelBuilder);
                    modelBuilder.ConfigurePubSoftAuditPersistence();
                }
            }
            """,
            """
            using Microsoft.Extensions.DependencyInjection;
            using PubSoft.EntityFrameworkCore;
            static class Wiring
            {
                static void Register(IServiceCollection services) => services.AddPubSoftEfCoreAuditPersistence<AppDb>();
            }
            """);
        Assert.Empty(diagnostics.Where(d => d.Id == "PUBSOFT065"));
    }

    [Fact]
    public void NoPersistenceRegistration_IsNotFlagged()
        => Assert.Empty(Ids("""
            using Microsoft.EntityFrameworkCore;
            using PubSoft.Domain;
            using PubSoft.EntityFrameworkCore;
            class AppDb : PubSoftDbContext
            {
                public AppDb(DbContextOptions<AppDb> options, ITenantContext tenant) : base(options, tenant) { }
                protected override void OnModelCreating(ModelBuilder modelBuilder)
                {
                    base.OnModelCreating(modelBuilder);
                }
            }
            """, "PUBSOFT065"));

    // ── cross-cutting ──

    [Fact]
    public void NonPubSoftDbContext_IsNeverFlagged()
        => Assert.Empty(Run("""
            using Microsoft.EntityFrameworkCore;
            class PlainDb : DbContext
            {
                public PlainDb(DbContextOptions options) : base(options) { }
                protected override void OnModelCreating(ModelBuilder modelBuilder)
                {
                    modelBuilder.Entity<int>();
                }
            }
            """));
}
