using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PubSoft.Analyzers;

/// <summary>
/// PUBSOFT067 - a public type rated <c>Stable</c> must not expose unrated or less-stable
/// PubSoft types in its public signature (base types, interfaces, generic constraints and
/// arguments, parameter/return/property/field types). A Stable promise is only as strong as
/// the weakest type in the consumer-visible shape, so the dependency direction must match
/// the tiering direction. BCL and third-party types are out of scope: their stability is the
/// consumer's pre-existing dependency concern, not this framework's tiering.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StabilityDependencyAnalyzer : DiagnosticAnalyzer
{
    /// <summary>PUBSOFT067 rule id.</summary>
    public const string StableExposesLessStableId = "PUBSOFT067";

    private const string ApiLevelAttributeName = "PubSoft.Core.ApiLevelAttribute";
    private const string ApiStabilityNamespacePrefix = "PubSoft.";

    private static readonly DiagnosticDescriptor Rule = new(
        StableExposesLessStableId,
        "Stable API must not expose unrated or less-stable types",
        "Stable '{0}' exposes '{1}' ({2}) in its public signature — rate the dependency Stable, re-tier the exposure, or exempt per-site with justification",
        "ApiStability",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            // No [ApiLevel] in the compilation means no tiering exists to enforce.
            if (start.Compilation.GetTypeByMetadataName(ApiLevelAttributeName) is null)
                return;

            start.RegisterSymbolAction(static context => AnalyzeType(context), SymbolKind.NamedType);
        });
    }

    private static void AnalyzeType(SymbolAnalysisContext context)
    {
        if (context.Symbol is not INamedTypeSymbol type)
            return;
        if (type.DeclaredAccessibility != Accessibility.Public)
            return;
        if (!IsPubSoftType(type))
            return;
        if (EffectiveLevel(type) != "Stable")
            return;

        foreach (var member in type.GetMembers())
        {
            if (member.DeclaredAccessibility != Accessibility.Public && member.DeclaredAccessibility != Accessibility.Protected)
                continue;
            if (member.IsImplicitlyDeclared)
                continue;

            foreach (var exposed in SignatureTypesOf(member))
            {
                foreach (var referenced in WalkTypeArguments(exposed))
                {
                    if (!IsPubSoftType(referenced))
                        continue;
                    var level = EffectiveLevel(referenced);
                    if (level == "Stable")
                        continue;
                    if (SymbolEqualityComparer.Default.Equals(referenced, type))
                        continue;

                    var location = member.Locations.Length > 0 ? member.Locations[0] : type.Locations[0];
                    if (IsExempted(location))
                        continue;
                    context.ReportDiagnostic(Diagnostic.Create(
                        Rule,
                        location,
                        type.ToDisplayString(),
                        referenced.ToDisplayString(),
                        level));
                }
            }
        }

        foreach (var baseExposure in BaseExposuresOf(type))
        {
            foreach (var referenced in WalkTypeArguments(baseExposure))
            {
                if (!IsPubSoftType(referenced) || SymbolEqualityComparer.Default.Equals(referenced, type))
                    continue;
                var level = EffectiveLevel(referenced);
                if (level == "Stable")
                    continue;

                var location = type.Locations[0];
                if (IsExempted(location))
                    continue;
                context.ReportDiagnostic(Diagnostic.Create(
                    Rule,
                    location,
                    type.ToDisplayString(),
                    referenced.ToDisplayString(),
                    level));
            }
        }
    }

    private static System.Collections.Generic.IEnumerable<ITypeSymbol> BaseExposuresOf(INamedTypeSymbol type)
    {
        if (type.BaseType is not null)
            yield return type.BaseType;
        foreach (var iface in type.Interfaces)
            yield return iface;
    }

    private static System.Collections.Generic.IEnumerable<ITypeSymbol> SignatureTypesOf(ISymbol member)
    {
        switch (member)
        {
            case IMethodSymbol method:
                if (method.MethodKind is MethodKind.PropertyGet or MethodKind.PropertySet)
                    yield break; // property types are reported on the property itself
                if (!method.ReturnsVoid)
                    yield return method.ReturnType;
                foreach (var parameter in method.Parameters)
                    yield return parameter.Type;
                foreach (var typeParameter in method.TypeParameters)
                    foreach (var constraint in typeParameter.ConstraintTypes)
                        yield return constraint;
                break;
            case IPropertySymbol property:
                yield return property.Type;
                break;
            case IFieldSymbol field:
                yield return field.Type;
                break;
            case IEventSymbol eventSymbol:
                yield return eventSymbol.Type;
                break;
        }
    }

    private static System.Collections.Generic.IEnumerable<INamedTypeSymbol> WalkTypeArguments(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named)
        {
            yield return named;
            foreach (var argument in named.TypeArguments)
                foreach (var nested in WalkTypeArguments(argument))
                    yield return nested;
        }
        else if (type is IArrayTypeSymbol array)
        {
            foreach (var nested in WalkTypeArguments(array.ElementType))
                yield return nested;
        }
    }

    private static bool IsPubSoftType(INamedTypeSymbol type)
    {
        var ns = type.ContainingNamespace?.ToDisplayString();
        return ns is not null && (ns == "PubSoft" || ns.StartsWith(ApiStabilityNamespacePrefix, System.StringComparison.Ordinal));
    }

    private static string EffectiveLevel(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            foreach (var attribute in current.GetAttributes())
            {
                if (attribute.AttributeClass?.ToDisplayString() != ApiLevelAttributeName)
                    continue;
                if (attribute.ConstructorArguments.Length > 0
                    && attribute.ConstructorArguments[0].Value is int level)
                    return level switch
                    {
                        0 => "Stable",
                        1 => "Preview",
                        2 => "Experimental",
                        _ => "unrated",
                    };
            }
        }
        return "unrated";
    }

    private static bool IsExempted(Location location)
    {
        if (!location.IsInSource)
            return false;
        var line = location.GetLineSpan();
        var text = location.SourceTree?.GetText();
        if (text is null)
            return false;
        var lineText = text.Lines.Count > line.StartLinePosition.Line
            ? text.Lines[line.StartLinePosition.Line].ToString()
            : string.Empty;
        return Exemption.IsExempt(lineText, StableExposesLessStableId);
    }
}
