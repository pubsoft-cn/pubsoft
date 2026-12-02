using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PubSoft.ConsumerAnalyzers;

/// <summary>
/// PUBSOFT039 — a pipeline extension marked <c>[RequiresServices]</c> must have a matching
/// registration in the same compilation: either a method marked <c>[RegistersServices]</c>
/// declaring the type, or a direct AddScoped/AddSingleton/AddTransient (and TryAdd* variants)
/// invocation naming it. PubSoft middleware resolves these dependencies per request through
/// RequestServices, outside ValidateOnBuild reach - the historical failure mode is a mounted
/// middleware whose dependencies were never registered, silently degrading to a no-op.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ServicePairingAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "PUBSOFT039";

    private const string RequiresAttributeName = "PubSoft.Registration.RequiresServicesAttribute";
    private const string RegistersAttributeName = "PubSoft.Registration.RegistersServicesAttribute";

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId,
        "Pipeline extension requires services that are never registered",
        "'{0}' requires service '{1}' which is never registered in this compilation - the feature resolves it per request and silently degrades to a no-op; call the matching Add* registration method (or annotate a host wrapper with [RegistersServices])",
        "PubSoft.Usage",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly ImmutableHashSet<string> RegistrationMethodNames = ImmutableHashSet.Create(
        "AddScoped", "AddSingleton", "AddTransient",
        "TryAddScoped", "TryAddSingleton", "TryAddTransient");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var registered = new ConcurrentBag<ITypeSymbol>();
            var required = new ConcurrentBag<(ITypeSymbol Type, string MemberName, Location Location)>();

            start.RegisterSyntaxNodeAction(
                nodeContext => CollectInvocation(nodeContext, registered, required),
                SyntaxKind.InvocationExpression);

            start.RegisterCompilationEndAction(end =>
            {
                var set = new HashSet<ITypeSymbol>(registered, SymbolEqualityComparer.Default);
                foreach (var entry in required)
                {
                    if (!set.Contains(entry.Type))
                        end.ReportDiagnostic(Diagnostic.Create(Rule, entry.Location, entry.MemberName, entry.Type.Name));
                }
            });
        });
    }

    private static void CollectInvocation(
        SyntaxNodeAnalysisContext context,
        ConcurrentBag<ITypeSymbol> registered,
        ConcurrentBag<(ITypeSymbol Type, string MemberName, Location Location)> required)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method)
            return;

        foreach (var type in GetAttributeTypes(method, RequiresAttributeName))
            required.Add((type, method.Name, invocation.GetLocation()));

        foreach (var type in GetAttributeTypes(method, RegistersAttributeName))
            registered.Add(type);

        CollectDirectRegistration(method, invocation, context.SemanticModel, context.CancellationToken, registered);
    }

    private static IEnumerable<ITypeSymbol> GetAttributeTypes(IMethodSymbol method, string attributeName)
    {
        // Reduced extension methods carry the original method's attributes.
        foreach (var attribute in method.GetAttributes())
        {
            var attributeClass = attribute.AttributeClass;
            if (attributeClass is null || attributeClass.ToDisplayString() != attributeName)
                continue;

            foreach (var argument in attribute.ConstructorArguments)
            {
                if (argument.Kind != TypedConstantKind.Array)
                {
                    if (argument.Value is ITypeSymbol single)
                        yield return single;
                    continue;
                }
                foreach (var element in argument.Values)
                {
                    if (element.Value is ITypeSymbol type)
                        yield return type;
                }
            }
        }
    }

    private static void CollectDirectRegistration(
        IMethodSymbol method,
        InvocationExpressionSyntax invocation,
        SemanticModel semanticModel,
        System.Threading.CancellationToken cancellationToken,
        ConcurrentBag<ITypeSymbol> registered)
    {
        if (!RegistrationMethodNames.Contains(method.Name))
            return;

        var containingNamespace = method.ContainingNamespace?.ToDisplayString();
        if (containingNamespace is null || !containingNamespace.StartsWith("Microsoft.Extensions.DependencyInjection", System.StringComparison.Ordinal))
            return;

        if (method.IsGenericMethod && method.TypeArguments.Length > 0)
        {
            if (method.TypeArguments[0] is ITypeSymbol genericService)
                registered.Add(genericService);
            return;
        }

        // Non-generic overloads: s.AddScoped(typeof(TService)) or the two-type form - the
        // extension receiver is not in the argument list, so serviceType is the first argument.
        if (invocation.ArgumentList.Arguments.Count == 0)
            return;
        if (invocation.ArgumentList.Arguments[0].Expression is TypeOfExpressionSyntax typeOf &&
            semanticModel.GetTypeInfo(typeOf.Type, cancellationToken).Type is { } serviceType)
            registered.Add(serviceType);
    }
}
