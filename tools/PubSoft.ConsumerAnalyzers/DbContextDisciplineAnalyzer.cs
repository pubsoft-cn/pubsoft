using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PubSoft.ConsumerAnalyzers;

/// <summary>
/// Compile-time discipline for <c>PubSoftDbContext</c> subclasses. The base context drives
/// tenant/member query filters, soft-delete conversion and entity-level auditing through
/// constructor-injected services and <c>OnModelCreating</c> configuration; every one of these
/// behaviors fails silently when the subclass wires them halfway:
///
/// PUBSOFT063 — entity-level auditing requires the <c>ISaveChangesHook</c> constructor
/// parameter to be declared and passed through to the base constructor. When the derived
/// ctor omits it, DI can never deliver the registered audit hook: request-level audit rows
/// keep appearing while entity-change rows silently stay at zero. Only reported when the
/// compilation registers audit change capture (<c>AddPubSoftAuditChangeCapture</c>), so
/// hosts without entity auditing are not disturbed.
///
/// PUBSOFT064 — an <c>OnModelCreating</c> override that never calls
/// <c>base.OnModelCreating(modelBuilder)</c> drops every global filter the base applies:
/// tenant isolation, member scoping and soft-delete visibility all silently vanish.
///
/// PUBSOFT065 — registering <c>AddPubSoftEfCoreAuditPersistence&lt;T&gt;</c> registers the
/// audit pipeline services but does not map the audit entities; the tables then do not exist
/// and finalization fails at runtime. The mapped model requires
/// <c>ConfigurePubSoftAuditPersistence()</c> inside the context's <c>OnModelCreating</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DbContextDisciplineAnalyzer : DiagnosticAnalyzer
{
    /// <summary>Audit hook passthrough rule id.</summary>
    public const string HookPassthroughId = "PUBSOFT063";
    /// <summary>Base OnModelCreating call rule id.</summary>
    public const string BaseCallId = "PUBSOFT064";
    /// <summary>Audit entity mapping rule id.</summary>
    public const string AuditMappingId = "PUBSOFT065";

    private const string DbContextTypeName = "PubSoft.EntityFrameworkCore.PubSoftDbContext";
    private const string HookTypeName = "PubSoft.EntityFrameworkCore.ISaveChangesHook";
    private const string AuditCaptureMethodName = "AddPubSoftAuditChangeCapture";
    private const string AuditPersistenceMethodName = "AddPubSoftEfCoreAuditPersistence";
    private const string ConfigureAuditMethodName = "ConfigurePubSoftAuditPersistence";

    private static readonly DiagnosticDescriptor HookPassthroughRule = new DiagnosticDescriptor(
        HookPassthroughId,
        "DbContext constructor cannot receive the audit save-changes hook",
        "'{0}' derives from PubSoftDbContext but no constructor passes an ISaveChangesHook to the base constructor - entity-level auditing is registered yet stays at zero rows; add an 'ISaveChangesHook? saveChangesHook = null' ctor parameter and pass it through",
        "PubSoft.Usage",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly DiagnosticDescriptor BaseCallRule = new DiagnosticDescriptor(
        BaseCallId,
        "OnModelCreating override never calls the base implementation",
        "'{0}' overrides OnModelCreating without calling base.OnModelCreating(modelBuilder) - the base applies the tenant, member and soft-delete global query filters; skipping it silently disables row-level isolation",
        "PubSoft.Usage",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly DiagnosticDescriptor AuditMappingRule = new DiagnosticDescriptor(
        AuditMappingId,
        "Audit persistence registered without mapping the audit entities",
        "AddPubSoftEfCoreAuditPersistence<{0}> registers the audit services but the audit entities are not part of the model - the tables will not exist; call modelBuilder.ConfigurePubSoftAuditPersistence() inside the context's OnModelCreating",
        "PubSoft.Usage",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
        => ImmutableArray.Create(HookPassthroughRule, BaseCallRule, AuditMappingRule);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var contexts = new ConcurrentBag<(INamedTypeSymbol Symbol, ClassDeclarationSyntax Declaration)>();
            var hasAuditCapture = new ConcurrentBag<bool>();
            var auditPersistenceTargets = new ConcurrentBag<(ITypeSymbol ContextType, Location Location)>();

            start.RegisterSyntaxNodeAction(
                nodeContext => CollectClass(nodeContext, contexts),
                SyntaxKind.ClassDeclaration);
            start.RegisterSyntaxNodeAction(
                nodeContext => CollectInvocation(nodeContext, hasAuditCapture, auditPersistenceTargets),
                SyntaxKind.InvocationExpression);

            start.RegisterCompilationEndAction(end =>
            {
                var auditCaptureRegistered = !hasAuditCapture.IsEmpty;

                // Partial classes yield one entry per part around a shared symbol - analyze each
                // context type once, using the first declaration for diagnostic locations.
                var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
                foreach (var entry in contexts)
                {
                    if (!seen.Add(entry.Symbol))
                        continue;
                    AnalyzeContext(end, entry.Symbol, entry.Declaration, auditCaptureRegistered);
                }

                foreach (var target in auditPersistenceTargets)
                    AnalyzeAuditMapping(end, target.ContextType, target.Location);
            });
        });
    }

    private static void CollectClass(
        SyntaxNodeAnalysisContext context,
        ConcurrentBag<(INamedTypeSymbol Symbol, ClassDeclarationSyntax Declaration)> contexts)
    {
        var declaration = (ClassDeclarationSyntax)context.Node;
        if (context.SemanticModel.GetDeclaredSymbol(declaration, context.CancellationToken) is not INamedTypeSymbol symbol)
            return;
        if (!DerivesFromPubSoftDbContext(symbol))
            return;
        contexts.Add((symbol, declaration));
    }

    private static void CollectInvocation(
        SyntaxNodeAnalysisContext context,
        ConcurrentBag<bool> hasAuditCapture,
        ConcurrentBag<(ITypeSymbol ContextType, Location Location)> auditPersistenceTargets)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method)
            return;

        if (method.Name == AuditCaptureMethodName)
            hasAuditCapture.Add(true);

        if (method.Name == AuditPersistenceMethodName && method.IsGenericMethod && method.TypeArguments.Length == 1)
            auditPersistenceTargets.Add((method.TypeArguments[0], invocation.GetLocation()));
    }

    private static void AnalyzeContext(
        CompilationAnalysisContext context,
        INamedTypeSymbol symbol,
        ClassDeclarationSyntax declaration,
        bool auditCaptureRegistered)
    {
        if (auditCaptureRegistered && !CanReceiveHook(symbol))
            context.ReportDiagnostic(Diagnostic.Create(HookPassthroughRule, declaration.Identifier.GetLocation(), symbol.Name));

        foreach (var method in EnumerateOnModelCreatingOverrides(symbol))
        {
            if (!CallsBaseOnModelCreating(method))
                context.ReportDiagnostic(Diagnostic.Create(
                    BaseCallRule, method.Identifier.GetLocation(), symbol.Name));
        }
    }

    private static void AnalyzeAuditMapping(
        CompilationAnalysisContext context,
        ITypeSymbol contextType,
        Location registrationLocation)
    {
        if (contextType is not INamedTypeSymbol named)
            return;
        // Contexts defined in referenced assemblies have no syntax here: absence of evidence
        // is not evidence of absence. Reporting anyway misfires on the recommended complete-form
        // architecture (context in Xxx.EntityFrameworkCore, registration in Xxx.Host) - stay silent.
        if (named.DeclaringSyntaxReferences.Length == 0)
            return;
        var overrides = EnumerateOnModelCreatingOverrides(named).ToArray();
        if (overrides.Length == 0)
        {
            context.ReportDiagnostic(Diagnostic.Create(AuditMappingRule, registrationLocation, named.Name));
            return;
        }
        var maps = overrides.Any(method =>
            method.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(invocation =>
                invocation.Expression is MemberAccessExpressionSyntax memberAccess &&
                memberAccess.Name.Identifier.Text == ConfigureAuditMethodName));
        if (!maps)
            context.ReportDiagnostic(Diagnostic.Create(AuditMappingRule, registrationLocation, named.Name));
    }

    private static bool CanReceiveHook(INamedTypeSymbol symbol)
    {
        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is not ClassDeclarationSyntax declaration)
                continue;

            // Primary-constructor form: class AppDb(..., ISaveChangesHook? hook) : PubSoftDbContext(..., hook).
            if (declaration.ParameterList is { } primaryParameters && primaryParameters.Parameters.Count > 0 &&
                PassesHookToBase(primaryParameters.Parameters, BaseInitializerArguments(declaration)))
                return true;

            foreach (var constructor in declaration.Members.OfType<ConstructorDeclarationSyntax>())
            {
                if (constructor.Initializer is null)
                    continue;
                // A this(...) chain defers to another constructor of the same class, which is
                // itself examined - never satisfying on its own, never a violation either.
                if (constructor.Initializer.IsKind(SyntaxKind.ThisConstructorInitializer))
                    continue;
                if (PassesHookToBase(constructor.ParameterList.Parameters, constructor.Initializer.ArgumentList))
                    return true;
            }
        }
        return false;
    }

    private static ArgumentListSyntax? BaseInitializerArguments(ClassDeclarationSyntax declaration)
        => declaration.BaseList?.Types
            .OfType<PrimaryConstructorBaseTypeSyntax>()
            .Select(baseType => baseType.ArgumentList)
            .FirstOrDefault();

    private static bool PassesHookToBase(
        SeparatedSyntaxList<ParameterSyntax> parameters,
        ArgumentListSyntax? argumentList)
    {
        if (argumentList is null)
            return false;
        var hookParameters = parameters
            .Where(parameter => parameter.Type is not null && parameter.Type.ToString().Contains("ISaveChangesHook"))
            .Select(parameter => parameter.Identifier.Text)
            .ToArray();
        if (hookParameters.Length == 0)
            return false;
        return argumentList.Arguments
            .SelectMany(argument => argument.Expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
            .Any(identifier => hookParameters.Contains(identifier.Identifier.Text));
    }

    private static System.Collections.Generic.IEnumerable<MethodDeclarationSyntax> EnumerateOnModelCreatingOverrides(INamedTypeSymbol symbol)
    {
        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is not ClassDeclarationSyntax declaration)
                continue;
            foreach (var method in declaration.Members.OfType<MethodDeclarationSyntax>())
            {
                if (method.Identifier.Text != "OnModelCreating")
                    continue;
                if (!method.Modifiers.Any(SyntaxKind.OverrideKeyword))
                    continue;
                yield return method;
            }
        }
    }

    private static bool CallsBaseOnModelCreating(MethodDeclarationSyntax method)
        => method.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(invocation =>
            invocation.Expression is MemberAccessExpressionSyntax memberAccess &&
            memberAccess.Expression is BaseExpressionSyntax &&
            memberAccess.Name.Identifier.Text == "OnModelCreating");

    private static bool DerivesFromPubSoftDbContext(INamedTypeSymbol symbol)
    {
        for (var current = symbol.BaseType; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == DbContextTypeName)
                return true;
        }
        return false;
    }
}
