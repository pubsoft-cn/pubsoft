using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace PubSoft.AspNetCore.Docs;

/// <summary>
/// Builds the API docs catalog once per process: EndpointDataSource enumeration
/// (covers every route regardless of ApiController), controller XML doc comments,
/// declared return types, bounded reflection schemas, and the optional semantic overlay.
/// </summary>
public sealed class ApiDocsCatalogService
{

    private static readonly NullabilityInfoContext Nullability = new();
    private readonly TimeProvider _timeProvider = TimeProvider.System;
    private readonly EndpointDataSource _endpoints;
    private readonly IHostEnvironment _env;
    private readonly ApiDocsOptions _options;
    private readonly object _lock = new();
    private object? _catalog;

    /// <summary>Creates the catalog service over discovered endpoints.</summary>
    public ApiDocsCatalogService(EndpointDataSource endpoints, IHostEnvironment env,
        IOptions<ApiDocsOptions> options)
    { _endpoints = endpoints; _env = env; _options = options.Value; }

    /// <summary>The built catalog (cached; rebuild via <see cref="Invalidate"/>).</summary>
    public object GetCatalog()
    {
        lock (_lock) return _catalog ??= Build();
    }

    /// <summary>Drop the cached catalog so the next <see cref="GetCatalog"/> rebuilds.</summary>
    public void Invalidate()
    {
        lock (_lock) _catalog = null;
    }

    // path params are always required; otherwise consult NRT metadata + default value
    private static bool IsRequired(ControllerParameterDescriptor p)
        => string.Equals(p.BindingInfo?.BindingSource?.Id, "Path", System.StringComparison.Ordinal)
           || (!p.ParameterInfo.HasDefaultValue
               && Nullable.GetUnderlyingType(p.ParameterType) is null
               && Nullability.Create(p.ParameterInfo).ReadState != NullabilityState.Nullable);

    private static bool IsNullable(ParameterInfo p)
        => Nullable.GetUnderlyingType(p.ParameterType) is not null
           || (!p.ParameterType.IsValueType
               && Nullability.Create(p).ReadState == NullabilityState.Nullable);

    private static bool IsNullable(PropertyInfo p)
        => Nullable.GetUnderlyingType(p.PropertyType) is not null
           || (!p.PropertyType.IsValueType
               && Nullability.Create(p).ReadState == NullabilityState.Nullable);

    private static string DefaultGroup(string path)
    {
        var segs = path.Trim('/').Split('/');
        return segs.Length >= 2 ? $"{segs[0]}/{segs[1]}" : segs[0];
    }

    private static string FriendlyName(Type t)
    {
        if (Nullable.GetUnderlyingType(t) is { } u) return FriendlyName(u) + "?";
        if (t.IsArray) return FriendlyName(t.GetElementType()!) + "[]";
        if (t.IsGenericType)
            return t.Name[..t.Name.IndexOf('`')] + "<" + string.Join(",", t.GetGenericArguments().Select(FriendlyName)) + ">";
        return t.Name;
    }

    private static string FullFriendlyName(Type t)
    {
        if (Nullable.GetUnderlyingType(t) is { } u) return FullFriendlyName(u) + "?";
        if (t.IsArray) return FullFriendlyName(t.GetElementType()!) + "[]";
        if (t.IsGenericType)
        {
            var n = (t.FullName ?? t.Name).Replace('+', '.');
            n = n[..n.IndexOf('`')];
            return n + "<" + string.Join(",", t.GetGenericArguments().Select(FullFriendlyName)) + ">";
        }
        return (t.FullName ?? t.Name).Replace('+', '.');
    }

    /// <summary>Parse every *.xml doc file next to the entry assembly set.</summary>
    private static XmlDocs LoadXmlDocs()
    {
        var methods = new Dictionary<string, XmlMember>(System.StringComparer.Ordinal);
        var properties = new Dictionary<string, string>(System.StringComparer.Ordinal);
        var types = new Dictionary<string, string>(System.StringComparer.Ordinal);
        string[] files;
        try
        {
            files = Directory.GetFiles(AppContext.BaseDirectory, "*.xml");
        }
        catch
        {
            return new XmlDocs(methods, properties, types);
        }
        foreach (var f in files)
        {
            try
            {
                var doc = XDocument.Load(f);
                foreach (var m in doc.Descendants("member"))
                {
                    var name = m.Attribute("name")?.Value;
                    if (name == null || name.Length < 3) continue;
                    var summary = m.Element("summary")?.Value.Trim();
                    if (name.StartsWith("M:", StringComparison.Ordinal))
                    {
                        var ps = m.Elements("param")
                            .ToDictionary(p => p.Attribute("name")?.Value ?? "", p => p.Value.Trim());
                        methods.TryAdd(name[2..], new XmlMember(summary, ps));
                    }
                    else if (summary is not null && name.StartsWith("P:", StringComparison.Ordinal))
                    {
                        properties.TryAdd(name[2..], summary);
                    }
                    else if (summary is not null && name.StartsWith("T:", StringComparison.Ordinal))
                    {
                        types.TryAdd(name[2..], summary);
                    }
                }
            }
            catch { /* pubsoft:exempt PUBSOFT041 "malformed xml doc file never blocks catalog generation" */ }
        }
        return new XmlDocs(methods, properties, types);
    }

    private static string? XmlMemberKey(MethodInfo m)
    {
        var t = m.DeclaringType;
        if (t == null) return null;
        var ps = m.GetParameters();
        var signature = ps.Length == 0 ? "" : $"({string.Join(",", ps.Select(p => XmlTypeName(p.ParameterType)))})";
        return $"{t.FullName}.{m.Name}{signature}";
    }

    private static string XmlTypeName(Type t)
    {
        if (t.IsGenericParameter) return t.Name;
        var n = t.FullName ?? t.Name;
        if (t.IsGenericType)
            n = n[..n.IndexOf('`')] + "{" + string.Join(",", t.GetGenericArguments().Select(XmlTypeName)) + "}";
        return n;
    }

    private static string XmlTypeDocKey(Type t)
    {
        if (t.IsGenericType) t = t.GetGenericTypeDefinition();
        return (t.FullName ?? t.Name).Replace('+', '.');
    }

    private static string XmlPropertyKey(PropertyInfo p)
        => p.DeclaringType is { } dt ? XmlTypeDocKey(dt) + "." + p.Name : p.Name;

    private object Build()
    {
        var xml = LoadXmlDocs();
        var (overlay, extra) = LoadOverlay();
        var items = new List<object>();
        var schemaCache = new Dictionary<(Type Type, bool? Nullable), Dictionary<string, object?>>();

        foreach (var ep in _endpoints.Endpoints.OfType<RouteEndpoint>())
        {
            if (ep.RoutePattern.RawText is not { } raw || raw.Length == 0) continue;
            if (IsOwnEndpoint(raw)) continue;

            var path = "/" + raw.TrimStart('/');
            var methods = ep.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
            var method = methods?.FirstOrDefault(m => m is not ("OPTIONS" or "HEAD")) ?? "GET";
            var cad = ep.Metadata.GetMetadata<ControllerActionDescriptor>();
            if (cad == null && !_options.IncludeNonActionEndpoints) continue;
            if (raw.Contains('*')) continue; // catch-all SPA fallback 等永远不入目录

            string? summary = null;
            var paramDocs = new Dictionary<string, string>(System.StringComparer.Ordinal);
            string? returns = null;
            object? responseSchema = null;
            var ps = new List<object>();

            if (cad != null)
            {
                var key = XmlMemberKey(cad.MethodInfo);
                if (key != null && xml.Methods.TryGetValue(key, out var member))
                {
                    summary = member.Summary;
                    paramDocs = member.Params;
                }
                var responseType = ResolveResponseType(ep, cad);
                returns = responseType is null ? null : FriendlyName(responseType);
                responseSchema = responseType is null || !_options.IncludeTypeSchemas
                    ? null : BuildSchema(responseType, xml, nullable: null, schemaCache);
                ps = cad.Parameters.Select(p =>
                {
                    var cpd = p as ControllerParameterDescriptor;
                    return new
                    {
                        name = p.Name,
                        at = p.BindingInfo?.BindingSource?.Id ?? "query",
                        type = FriendlyName(p.ParameterType),
                        required = cpd is not null && IsRequired(cpd),
                        doc = paramDocs.TryGetValue(p.Name, out var pd) ? pd : null,
                        schema = cpd is null || !_options.IncludeTypeSchemas
                            ? null : BuildSchema(p.ParameterType, xml, IsNullable(cpd.ParameterInfo), schemaCache)
                    };
                }).Cast<object>().ToList();
            }

            overlay.TryGetValue($"{method} {path}", out var ov);
            // honest labeling: overlay or an explicit host detector wins; built-in metadata
            // detection reports only facts. Undetected auth must not be guessed.
            var auth = ov?.Auth
                ?? DetectHostAuth(ep)
                ?? (_options.DetectAuthMetadata ? DetectBuiltInAuth(ep) : null)
                ?? "unknown";

            items.Add(new
            {
                method,
                path,
                summary,
                group = ov?.Group ?? _options.GroupBy?.Invoke(method, path) ?? DefaultGroup(path),
                note = ov?.Note,
                auth,
                returns,
                responseSchema,
                parameters = ps,
                example = ov?.Example,
                controller = cad?.ControllerName
            });
        }

        foreach (var e in _options.ExtraEndpoints.Concat(extra))
            items.Add(new
            {
                method = e.Method,
                path = e.Path,
                summary = e.Summary,
                group = e.Group ?? "misc",
                note = e.Note,
                auth = e.Auth,
                returns = (string?)null,
                responseSchema = (object?)null,
                parameters = Array.Empty<object>(),
                example = e.Example,
                controller = (string?)null
            });

        var groups = items
            .GroupBy(i => (string)((dynamic)i).group)
            .OrderBy(g => g.Key)
            .Select(g => new { name = g.Key, endpoints = g.OrderBy(e => ((dynamic)e).path).Cast<object>().ToList() })
            .ToList();
        return new { title = _options.Title, generatedAt = _timeProvider.GetUtcNow(), groups };
    }

    private string? DetectHostAuth(RouteEndpoint ep)
    {
        var label = _options.AuthDetector?.Invoke(ep);
        return string.IsNullOrWhiteSpace(label) ? null : label;
    }

    private static string? DetectBuiltInAuth(RouteEndpoint ep)
    {
        if (ep.Metadata.GetMetadata<IAllowAnonymous>() is not null) return "open";
        // AuthorizeAttribute is endpoint metadata via IAuthorizeData; globally registered
        // MVC authorization filters are materialized into endpoint metadata as filter instances.
        return ep.Metadata.GetMetadata<IAuthorizeData>() is not null
            || ep.Metadata.Any(m => m is IAuthorizationFilter or IAsyncAuthorizationFilter)
                ? "jwt" : null;
    }

    private static Type? ResolveResponseType(RouteEndpoint ep, ControllerActionDescriptor cad)
    {
        var declared = LogicalReturnType(cad.MethodInfo.ReturnType);
        if (declared is not null && declared != typeof(object)) return declared;
        var metadata = ep.Metadata.OfType<IProducesResponseTypeMetadata>()
            .Select(m => new ResponseTypeMetadata(m.Type, m.StatusCode))
            .Concat(ep.Metadata.OfType<IApiResponseMetadataProvider>()
                .Select(m => new ResponseTypeMetadata(m.Type, m.StatusCode)));
        return metadata
            .Where(m => m.Type is not null && m.Type != typeof(void))
            .OrderBy(m => m.StatusCode is >= 200 and < 300 ? 0 : 1)
            .ThenBy(m => m.StatusCode == StatusCodes.Status200OK ? 0 : m.StatusCode is 0 or StatusCodes.Status201Created ? 1 : 2)
            .Select(m => m.Type)
            .FirstOrDefault() ?? declared;
    }

    private static Type? LogicalReturnType(Type t)
    {
        if (t == typeof(void) || t == typeof(Task) || t == typeof(ValueTask)) return null;
        if (t.IsGenericType)
        {
            var def = t.GetGenericTypeDefinition();
            if (def == typeof(Task<>) || def == typeof(ValueTask<>))
                return LogicalReturnType(t.GetGenericArguments()[0]);
            if (def == typeof(ActionResult<>))
                return LogicalReturnType(t.GetGenericArguments()[0]);
        }
        return typeof(IActionResult).IsAssignableFrom(t) || typeof(IResult).IsAssignableFrom(t) ? null : t;
    }

    // ---------- bounded reflection schemas ----------

    private Dictionary<string, object?> BuildSchema(Type type, XmlDocs xml, bool? nullable,
        Dictionary<(Type Type, bool? Nullable), Dictionary<string, object?>> cache)
    {
        var key = (type, nullable);
        if (cache.TryGetValue(key, out var cached)) return cached;
        var budget = new SchemaBudget(_options.MaxSchemaNodes);
        var schema = BuildSchemaNode(type, xml, depth: 1, new HashSet<Type>(), budget, nullable)!;
        cache[key] = schema;
        return schema;
    }

    private Dictionary<string, object?>? BuildSchemaNode(Type type, XmlDocs xml, int depth,
        HashSet<Type> path, SchemaBudget budget, bool? nullable)
    {
        var isNullable = nullable == true;
        if (Nullable.GetUnderlyingType(type) is { } nullableUnderlying)
        {
            isNullable = true;
            type = nullableUnderlying;
        }
        if (!budget.TryConsume())
            return null;

        if (TryGetDictionaryTypes(type, out var keyType, out var valueType))
        {
            var node = NewNode("dictionary", type, isNullable);
            var keySchema = BuildSchemaNode(keyType, xml, depth, new HashSet<Type>(path), budget, nullable: null);
            if (keySchema is null) return Truncate(node, "budget");
            node["key"] = keySchema;
            var valueSchema = BuildSchemaNode(valueType, xml, depth, new HashSet<Type>(path), budget, nullable: null);
            if (valueSchema is null) return Truncate(node, "budget");
            node["element"] = valueSchema;
            return node;
        }

        if (TryGetEnumerableElement(type, out var elementType))
        {
            var node = NewNode("array", type, isNullable);
            var elementSchema = BuildSchemaNode(elementType, xml, depth, new HashSet<Type>(path), budget, nullable: null);
            if (elementSchema is null) return Truncate(node, "budget");
            node["element"] = elementSchema;
            return node;
        }

        if (type.IsEnum)
        {
            var node = NewNode("enum", type, isNullable);
            node["clrType"] = FullFriendlyName(type);
            node["enumValues"] = Enum.GetNames(type);
            if (xml.Types.TryGetValue(XmlTypeDocKey(type), out var enumDoc)) node["doc"] = enumDoc;
            return node;
        }

        if (IsPrimitiveLike(type))
            return NewNode("primitive", type, isNullable);

        if (IsOpaque(type))
            return NewNode("opaque", type, isNullable);

        var objectNode = NewNode("object", type, isNullable);
        objectNode["clrType"] = FullFriendlyName(type);
        if (type.IsInterface || type.IsAbstract) objectNode["open"] = true;
        if (xml.Types.TryGetValue(XmlTypeDocKey(type), out var typeDoc)) objectNode["doc"] = typeDoc;
        if (depth > Math.Max(1, _options.MaxSchemaDepth))
            return Truncate(objectNode, "depth");
        if (path.Contains(type))
            return Truncate(objectNode, "cycle");

        path.Add(type);
        try
        {
            var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(IncludeSchemaProperty)
                .OrderBy(p => p.MetadataToken)
                .ToList();
            var maxProperties = Math.Max(1, _options.MaxSchemaProperties);
            var truncationReason = properties.Count > maxProperties ? "properties" : null;
            var fields = new List<Dictionary<string, object?>>();
            foreach (var property in properties.Take(maxProperties))
            {
                var propertyNullable = IsNullable(property);
                var field = BuildSchemaNode(property.PropertyType, xml, depth + 1,
                    new HashSet<Type>(path), budget, propertyNullable);
                if (field is null)
                {
                    truncationReason = "budget";
                    break;
                }
                field["name"] = property.Name;
                field["required"] = IsRequiredProperty(property, propertyNullable);
                field["canWrite"] = property.SetMethod?.IsPublic == true;
                var jsonName = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name;
                if (jsonName is not null) field["jsonName"] = jsonName;
                if (xml.Properties.TryGetValue(XmlPropertyKey(property), out var propertyDoc)) field["doc"] = propertyDoc;
                fields.Add(field);
            }
            objectNode["fields"] = fields;
            if (truncationReason is not null) return Truncate(objectNode, truncationReason);
            return objectNode;
        }
        finally
        {
            path.Remove(type);
        }
    }

    private static Dictionary<string, object?> NewNode(string kind, Type type, bool nullable)
    {
        var node = new Dictionary<string, object?>(System.StringComparer.Ordinal)
        {
            ["kind"] = kind,
            ["type"] = FriendlyName(type)
        };
        if (nullable) node["nullable"] = true;
        return node;
    }

    private static Dictionary<string, object?> Truncate(Dictionary<string, object?> node, string reason)
    {
        node["truncated"] = true;
        node["truncatedReason"] = reason;
        return node;
    }

    private static bool IsRequiredProperty(PropertyInfo property, bool nullable)
    {
        if (property.GetCustomAttribute<RequiredAttribute>() is not null
            || property.GetCustomAttribute<JsonRequiredAttribute>() is not null
            || property.CustomAttributes.Any(a => string.Equals(a.AttributeType.Name, "RequiredMemberAttribute", System.StringComparison.Ordinal)))
            return true;
        if (property.GetCustomAttribute<DefaultValueAttribute>() is not null) return false;
        var state = Nullability.Create(property).ReadState;
        return state != NullabilityState.Unknown && !nullable;
    }

    private static bool IncludeSchemaProperty(PropertyInfo property)
    {
        if (property.GetIndexParameters().Length != 0
            || property.GetMethod is not { IsPublic: true, IsStatic: false })
            return false;
        var ignore = property.GetCustomAttribute<JsonIgnoreAttribute>();
        return ignore is null || ignore.Condition != JsonIgnoreCondition.Always;
    }

    private static bool IsPrimitiveLike(Type type)
        => type.IsPrimitive
           || type == typeof(string)
           || type == typeof(decimal)
           || type == typeof(DateTime)
           || type == typeof(DateTimeOffset)
           || type == typeof(DateOnly)
           || type == typeof(TimeOnly)
           || type == typeof(TimeSpan)
           || type == typeof(Guid)
           || type == typeof(Uri)
           || type == typeof(Version)
           || type == typeof(byte[]);

    private static bool IsOpaque(Type type)
        => type == typeof(object)
           || type == typeof(CancellationToken)
           || type == typeof(JsonElement)
           || type == typeof(JsonDocument)
           || typeof(Type).IsAssignableFrom(type)
           || typeof(Stream).IsAssignableFrom(type)
           || type.IsPointer
           || type.IsByRef
           || type.Namespace?.StartsWith("System", System.StringComparison.Ordinal) == true
           || type.Namespace?.StartsWith("Microsoft.", System.StringComparison.Ordinal) == true;

    private static bool TryGetEnumerableElement(Type type, out Type elementType)
    {
        elementType = typeof(object);
        if (type == typeof(string) || type == typeof(byte[])) return false;
        if (type.IsArray)
        {
            elementType = type.GetElementType()!;
            return true;
        }
        var enumerable = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            ? type
            : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        if (enumerable is null) return false;
        elementType = enumerable.GetGenericArguments()[0];
        return true;
    }

    private static bool TryGetDictionaryTypes(Type type, out Type keyType, out Type valueType)
    {
        keyType = typeof(object);
        valueType = typeof(object);
        var dictionary = new[] { type }.Concat(type.GetInterfaces())
            .FirstOrDefault(i => i.IsGenericType
                && (i.GetGenericTypeDefinition() == typeof(IDictionary<,>)
                    || i.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>)));
        if (dictionary is null) return false;
        var args = dictionary.GetGenericArguments();
        keyType = args[0];
        valueType = args[1];
        return true;
    }

    private bool IsOwnEndpoint(string raw)
    {
        var p = "/" + raw.TrimStart('/');
        // hosts may configure paths without a leading slash - normalize both sides
        return string.Equals(p, "/" + _options.CatalogPath.TrimStart('/'), System.StringComparison.Ordinal)
            || (_options.PagePath is { } pp && string.Equals(p, "/" + pp.TrimStart('/'), System.StringComparison.Ordinal));
    }

    private (Dictionary<string, OverlayEntry>, List<ApiDocExtraEndpoint>) LoadOverlay()
    {
        var map = new Dictionary<string, OverlayEntry>(System.StringComparer.Ordinal);
        var extra = new List<ApiDocExtraEndpoint>();
        if (string.IsNullOrEmpty(_options.OverlayPath)) return (map, extra);
        var f = Path.IsPathRooted(_options.OverlayPath)
            ? _options.OverlayPath
            : Path.Combine(_env.ContentRootPath, _options.OverlayPath);
        if (!File.Exists(f)) return (map, extra);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            if (doc.RootElement.TryGetProperty("endpoints", out var eps))
                foreach (var kv in eps.EnumerateObject())
                {
                    var v = kv.Value;
                    map[kv.Name] = new OverlayEntry(
                        v.TryGetProperty("group", out var g) ? g.GetString() : null,
                        v.TryGetProperty("note", out var n) ? n.GetString() : null,
                        v.TryGetProperty("auth", out var a) ? a.GetString() : null,
                        v.TryGetProperty("example", out var ex) ? ex.Clone() : null);
                }
            if (doc.RootElement.TryGetProperty("extra", out var xs))
                foreach (var e in xs.EnumerateArray())
                    extra.Add(new ApiDocExtraEndpoint
                    {
                        Method = e.TryGetProperty("method", out var m) ? m.GetString() ?? "WS" : "WS",
                        Path = e.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "",
                        Summary = e.TryGetProperty("summary", out var s) ? s.GetString() : null,
                        Group = e.TryGetProperty("group", out var g) ? g.GetString() : null,
                        Note = e.TryGetProperty("note", out var n) ? n.GetString() : null,
                        Auth = e.TryGetProperty("auth", out var a) ? a.GetString() ?? "open" : "open",
                        Example = e.TryGetProperty("example", out var ex) ? ex.Clone() : null
                    });
        }
        catch { /* pubsoft:exempt PUBSOFT041 "corrupt overlay never blocks doc generation" */ }
        return (map, extra);
    }

    // ---------- overlay ----------

    private sealed record OverlayEntry(string? Group, string? Note, string? Auth, JsonElement? Example);

    private sealed record ResponseTypeMetadata(Type? Type, int StatusCode);

    private sealed class SchemaBudget
    {
        private int _remaining;
        public SchemaBudget(int nodes) { _remaining = Math.Max(1, nodes); }
        public bool TryConsume()
        {
            if (_remaining <= 0) return false;
            _remaining--;
            return true;
        }
    }

    // ---------- XML doc ----------

    private sealed record XmlDocs(
        Dictionary<string, XmlMember> Methods,
        Dictionary<string, string> Properties,
        Dictionary<string, string> Types);

    private sealed record XmlMember(string? Summary, Dictionary<string, string> Params);
}
