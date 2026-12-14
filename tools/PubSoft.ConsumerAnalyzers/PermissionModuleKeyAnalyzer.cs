using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PubSoft.ConsumerAnalyzers;

/// <summary>
/// PUBSOFT066 — the module key an endpoint declares through <c>RequirePermissionAttribute</c>
/// must align with a <c>PermissionDefinition.ModuleKey</c> defined in the same compilation.
/// There is no runtime validation of this alignment: a misspelled key never matches any grant,
/// so the endpoint rejects every caller with a bare 403 and no log explains why - a silent
/// permanent lockout. Only reported when the compilation defines at least one module key;
/// hosts whose definitions live in a referenced assembly produce no diagnostics (the analyzer
/// cannot read their initializers across the assembly boundary) - suppress the rule in that
/// topology if any keys are still defined in-compilation.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PermissionModuleKeyAnalyzer : DiagnosticAnalyzer
{
    /// <summary>Rule id.</summary>
    public const string DiagnosticId = "PUBSOFT066";

    private const string RequirePermissionAttributeName = "PubSoft.Authorization.RequirePermissionAttribute";
    private const string PermissionDefinitionTypeName = "PubSoft.Authorization.PermissionDefinition";

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId,
        "Required permission module key is never defined",
        "module key '{0}' is required here but no PermissionDefinition in this compilation defines it - the endpoint will reject every caller with a silent 403; fix the spelling or add the definition (if module keys are defined in another assembly, suppress this diagnostic)",
        "PubSoft.Usage",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var required = new ConcurrentBag<(string Key, Location Location)>();
            var defined = new ConcurrentBag<string>();

            start.RegisterSyntaxNodeAction(
                nodeContext => CollectObjectCreation(nodeContext, required, defined),
                SyntaxKind.ObjectCreationExpression);
            start.RegisterSyntaxNodeAction(
                nodeContext => CollectAttribute(nodeContext, required),
                SyntaxKind.Attribute);

            start.RegisterCompilationEndAction(end =>
            {
                var definedKeys = new HashSet<string>(defined, System.StringComparer.Ordinal);
                if (definedKeys.Count == 0)
                    return;
                foreach (var entry in required)
                {
                    if (!definedKeys.Contains(entry.Key))
                        end.ReportDiagnostic(Diagnostic.Create(Rule, entry.Location, entry.Key));
                }
            });
        });
    }

    private static void CollectObjectCreation(
        SyntaxNodeAnalysisContext context,
        ConcurrentBag<(string Key, Location Location)> required,
        ConcurrentBag<string> defined)
    {
        var creation = (ObjectCreationExpressionSyntax)context.Node;
        var type = context.SemanticModel.GetTypeInfo(creation, context.CancellationToken).Type;
        if (type is null)
            return;

        if (type.ToDisplayString() == RequirePermissionAttributeName)
        {
            // new RequirePermissionAttribute(moduleKey, flags, ...) - moduleKey is positional first.
            var first = creation.ArgumentList?.Arguments.FirstOrDefault();
            if (first is not null && IsModuleKeyArgument(first))
                AddConstantKey(context, first.Expression, creation.GetLocation(), required);
            return;
        }

        if (type.ToDisplayString() != PermissionDefinitionTypeName || creation.Initializer is null)
            return;

        foreach (var assignment in creation.Initializer.Expressions.OfType<AssignmentExpressionSyntax>())
        {
            if (assignment.Left is IdentifierNameSyntax identifier && identifier.Identifier.Text == "ModuleKey")
            {
                var value = context.SemanticModel.GetConstantValue(assignment.Right, context.CancellationToken);
                if (value.HasValue && value.Value is string key)
                    defined.Add(key);
            }
        }
    }

    private static void CollectAttribute(
        SyntaxNodeAnalysisContext context,
        ConcurrentBag<(string Key, Location Location)> required)
    {
        var attribute = (AttributeSyntax)context.Node;
        if (context.SemanticModel.GetSymbolInfo(attribute, context.CancellationToken).Symbol is not IMethodSymbol constructor)
            return;
        if (constructor.ContainingType?.ToDisplayString() != RequirePermissionAttributeName)
            return;

        var first = attribute.ArgumentList?.Arguments.FirstOrDefault();
        if (first is null)
            return;
        // Positional first argument, or a named moduleKey argument.
        if (first.NameEquals is null || first.NameEquals.Name.Identifier.Text == "moduleKey")
            AddConstantKey(context, first.Expression, attribute.GetLocation(), required);
    }

    private static bool IsModuleKeyArgument(ArgumentSyntax argument)
        => argument.NameColon is null || argument.NameColon.Name.Identifier.Text == "moduleKey";

    private static void AddConstantKey(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax expression,
        Location location,
        ConcurrentBag<(string Key, Location Location)> required)
    {
        var value = context.SemanticModel.GetConstantValue(expression, context.CancellationToken);
        if (value.HasValue && value.Value is string key)
            required.Add((key, location));
    }
}
