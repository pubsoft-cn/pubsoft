using System.Globalization;
using PubSoft.Contracts;

namespace PubSoft.Outbound;

/// <summary>
/// A reflection-free contract field map built from delegate getters - the manual equivalent of
/// <c>ApiFieldAttribute</c> discovery. Pass to <see cref="ContractRequestBuilder"/> field-set
/// overloads for AOT/trimming-safe parameter building.
/// </summary>
public sealed class OutboundContractFieldSet
{
    private readonly OutboundContractField[] _fields;

    /// <summary>Creates a field set preserving declaration order.</summary>
    public OutboundContractFieldSet(IEnumerable<OutboundContractField> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        _fields = fields.ToArray();
        foreach (var field in _fields)
        {
            ArgumentNullException.ThrowIfNull(field);
            ArgumentException.ThrowIfNullOrWhiteSpace(field.ApiName);
            ArgumentNullException.ThrowIfNull(field.Getter);
        }
    }

    /// <summary>The declared fields in order.</summary>
    public IReadOnlyList<OutboundContractField> Fields => _fields;

    /// <summary>Builds string params from this field set - the reflection-free equivalent of <c>ContractRequestBuilder.BuildParams</c>.</summary>
    public Dictionary<string, string?> BuildParams(object request, params FieldSource[] excludeSources) // pubsoft:exempt PUBSOFT011 "param dictionary is populated/mutated by providers - parity with ContractRequestBuilder"
        => BuildParamsObject(request, excludeSources)
            .ToDictionary(pair => pair.Key, pair => FormatValue(pair.Value), StringComparer.Ordinal);

    /// <summary>Builds typed params from this field set - the reflection-free equivalent of <c>ContractRequestBuilder.BuildParamsObject</c>.</summary>
    public Dictionary<string, object?> BuildParamsObject(object request, params FieldSource[] excludeSources) // pubsoft:exempt PUBSOFT011 "param dictionary is populated/mutated by providers - parity with ContractRequestBuilder"
    {
        ArgumentNullException.ThrowIfNull(request);
        return Project(request, new HashSet<FieldSource>(excludeSources ?? []));
    }

    internal static void AddUnique(Dictionary<string, object?> values, string key, object? value)
    {
        if (!values.TryAdd(key, value))
            throw new InvalidOperationException($"Multiple contract fields map to wire name '{key}'.");
    }

    internal static string? FormatValue(object? value)
        => value switch
        {
            null => null,
            string text => text,
            bool boolean => boolean ? "true" : "false",
            DateTime dateTime => dateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            DateOnly dateOnly => dateOnly.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString()
        };

    internal Dictionary<string, object?> Project(object request, HashSet<FieldSource> excluded)
    {
        var path = !request.GetType().IsValueType ? new HashSet<object>(ReferenceEqualityComparer.Instance) : null;
        path?.Add(request);
        return ProjectCore(request, excluded, path);
    }

    private Dictionary<string, object?> ProjectCore(
        object request,
        HashSet<FieldSource> excluded,
        HashSet<object>? path)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var field in _fields)
        {
            if (excluded.Contains(field.Source))
                continue;

            var value = field.Getter(request);
            if (field.ShouldOmit is not null
                ? field.ShouldOmit(value)
                : field.Emit switch
                {
                    EmitBehavior.IgnoreIfNull => value is null,
                    EmitBehavior.IgnoreIfDefault => value is null
                        || (field.DefaultValue is not null && Equals(value, field.DefaultValue)),
                    _ => false
                })
                continue;

            if (field.Flatten && field.NestedFields is not null && value is not null)
            {
                var tracksReference = !value.GetType().IsValueType;
                if (tracksReference && !(path ??= new HashSet<object>(ReferenceEqualityComparer.Instance)).Add(value))
                    throw new InvalidOperationException($"Flattened contract contains a reference cycle at {value.GetType().Name}.");

                foreach (var nested in field.NestedFields.ProjectCore(value, excluded, path))
                    AddUnique(result, nested.Key, nested.Value);
                if (tracksReference)
                    path!.Remove(value);
            }
            else
            {
                AddUnique(result, field.ApiName, value);
            }
        }
        return result;
    }
}
