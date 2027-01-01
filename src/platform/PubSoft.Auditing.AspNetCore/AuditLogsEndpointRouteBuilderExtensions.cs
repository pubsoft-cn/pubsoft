using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Auditing;
using PubSoft.Auditing.AspNetCore;
using PubSoft.Auditing.EntityFrameworkCore;
using PubSoft.EntityFrameworkCore;

namespace Microsoft.AspNetCore.Builder;

/// <summary>Audit query endpoint mapping for hosts.</summary>
public static class AuditLogsEndpointRouteBuilderExtensions
{
    private static readonly JsonSerializerOptions s_jsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Maps <c>GET {pattern}</c> (paged list) and <c>GET {pattern}/{id}</c> (detail) over the
    /// EF audit persistence of <typeparamref name="TDbContext"/>. The endpoints are deliberately
    /// anonymous at the routing layer - attach the host's authorization policy through the returned
    /// convention builder (<c>.RequireAuthorization(...)</c>); the package never presumes a
    /// permission model. Responses are <c>Cache-Control: no-store</c> on both endpoints.
    /// Query parsing is strict: typed parameters that fail to parse answer 400, keywords longer
    /// than <see cref="AuditQueryEndpointOptions.MaxKeywordLength"/> answer 400, and inverted time
    /// ranges answer 400 - none of them degrade into silent partial queries. Cross-tenant reads
    /// are never controlled by query input; they are a static per-endpoint option. Fail-closed at
    /// map time: mapping without a registered query service (<c>AddPubSoftAuditQuery</c>) throws.
    /// </summary>
    /// <param name="endpoints">The endpoint route builder.</param>
    /// <param name="pattern">Route pattern for the list endpoint, e.g. <c>/identity/audit-logs</c>.
    /// Composite hosts map one pattern per domain context.</param>
    /// <param name="configure">Optional endpoint posture configuration.</param>
    public static IEndpointConventionBuilder MapPubSoftAuditLogs<TDbContext>(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        Action<AuditQueryEndpointOptions>? configure = null)
        where TDbContext : PubSoftDbContext
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        if (!pattern.StartsWith('/'))
            throw new ArgumentException("The audit endpoint pattern must be absolute (start with '/').", nameof(pattern));
        pattern = pattern.Length > 1 ? pattern.TrimEnd('/') : pattern;

        var options = (configure is null ? new AuditQueryEndpointOptions() : ApplyConfigure(configure)).Validate();

        using (var probe = endpoints.ServiceProvider.CreateScope())
        {
            if (probe.ServiceProvider.GetService<AuditLogQueryService<TDbContext>>() is null)
                throw new InvalidOperationException(
                    $"MapPubSoftAuditLogs requires the read side registered for {typeof(TDbContext).Name} - " +
                    "call services.AddPubSoftAuditQuery<TDbContext>() first.");
        }

        // The lambdas must bind as Delegate, not RequestDelegate: a lambda returning Task<IResult>
        // is implicitly convertible to RequestDelegate, which the overload resolver prefers - and as a
        // RequestDelegate the inner IResult is never executed, leaving 200-with-empty-body responses.
        Delegate listHandler = (HttpContext http) => ListAsync<TDbContext>(http, options);
        Delegate detailHandler = (HttpContext http, long id) => DetailAsync<TDbContext>(http, id, options);
        var list = endpoints.MapGet(pattern, listHandler);
        var detail = endpoints.MapGet(pattern + "/{id:long}", detailHandler);
        return new CompositeEndpointConventionBuilder(list, detail);
    }

    private static AuditQueryEndpointOptions ApplyConfigure(Action<AuditQueryEndpointOptions> configure)
    {
        var options = new AuditQueryEndpointOptions();
        configure(options);
        return options;
    }

    private static async Task<IResult> ListAsync<TDbContext>(HttpContext http, AuditQueryEndpointOptions options)
        where TDbContext : PubSoftDbContext
    {
        var query = http.Request.Query;
        if (!TryReadString(query, "keyword", out var keyword, out var keywordError, options.MaxKeywordLength))
            return keywordError;
        if (!TryParseEnum<AuditChangeKind>(query, "changeKind", out var changeKind, out var parseError)
            || !TryParseEnum<AuditKeywordMatch>(query, "keywordMatch", out var keywordMatch, out parseError)
            || !TryParseBool(query, "success", out var success, out parseError)
            || !TryParseBool(query, "includeTotalCount", out var includeTotalCount, out parseError, defaultValue: true)
            || !TryParseInt(query, "skip", out var skip, out parseError)
            || !TryParseInt(query, "take", out var take, out parseError, defaultValue: 20)
            || !TryParseDateTimeOffset(query, "startedAfter", out var startedAfter, out parseError)
            || !TryParseDateTimeOffset(query, "startedBefore", out var startedBefore, out parseError))
            return parseError;
        if (startedAfter.HasValue && startedBefore.HasValue && startedAfter > startedBefore)
            return BadRequest("startedAfter must not be later than startedBefore.");

        var filter = new AuditLogQueryFilter
        {
            EntityType = NullWhenEmpty(query["entityType"]),
            ChangeKind = changeKind,
            SubjectId = NullWhenEmpty(query["subjectId"]),
            Success = success,
            StartedAfter = startedAfter,
            StartedBefore = startedBefore,
            Category = NullWhenEmpty(query["category"]),
            Action = NullWhenEmpty(query["action"]),
            TargetType = NullWhenEmpty(query["targetType"]),
            TraceId = NullWhenEmpty(query["traceId"]),
            EntryPoint = NullWhenEmpty(query["entryPoint"]),
            OperationName = NullWhenEmpty(query["operationName"]),
            CorrelationId = NullWhenEmpty(query["correlationId"]),
            HttpMethod = NullWhenEmpty(query["httpMethod"]),
            PathPrefix = NullWhenEmpty(query["pathPrefix"]),
            Keyword = keyword,
            Skip = skip,
            Take = take,
            IncludeAllTenants = options.IncludeAllTenants,
            IncludeTotalCount = includeTotalCount ?? true,
            KeywordMatch = keywordMatch ?? AuditKeywordMatch.Substring,
            // keyword never becomes a boolean extraction oracle over payloads the caller cannot read
            KeywordIncludeDetail = options.ExposeSensitivePayloads,
        };

        var queryService = http.RequestServices.GetRequiredService<AuditLogQueryService<TDbContext>>();
        var page = await queryService.GetListAsync(filter, http.RequestAborted).ConfigureAwait(false);
        http.Response.Headers.CacheControl = "no-store";
        return Results.Json(new AuditLogPageDto
        {
            Items = page.Items.Select(AuditLogWireProjection.ToListItem).ToArray(),
            TotalCount = page.TotalCount,
        }, s_jsonOptions);
    }

    private static async Task<IResult> DetailAsync<TDbContext>(HttpContext http, long id, AuditQueryEndpointOptions options)
        where TDbContext : PubSoftDbContext
    {
        var queryService = http.RequestServices.GetRequiredService<AuditLogQueryService<TDbContext>>();
        var row = await queryService.GetAsync(id, options.IncludeAllTenants, http.RequestAborted).ConfigureAwait(false);
        if (row is null)
        {
            // Missing and cross-tenant rows are indistinguishable by design - existence never leaks.
            http.Response.Headers.CacheControl = "no-store";
            return Results.NotFound();
        }

        http.Response.Headers.CacheControl = "no-store";
        return Results.Json(AuditLogWireProjection.ToDetail(row, options.ExposeSensitivePayloads), s_jsonOptions);
    }

    private static string? NullWhenEmpty(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value;

    private static bool TryReadString(
        IQueryCollection query, string key, out string? value, out IResult error, int maxLength)
    {
        value = NullWhenEmpty(query[key]);
        error = Results.BadRequest();
        if (value is not null && value.Length > maxLength)
        {
            error = BadRequest($"{key} exceeds the maximum length of {maxLength}.");
            return false;
        }

        return true;
    }

    private static bool TryParseEnum<TEnum>(
        IQueryCollection query, string key, out TEnum? value, out IResult error)
        where TEnum : struct, Enum
    {
        value = null;
        error = Results.BadRequest();
        var raw = NullWhenEmpty(query[key]);
        if (raw is null) return true;
        if (Enum.TryParse<TEnum>(raw, ignoreCase: false, out var parsed) && Enum.IsDefined(parsed))
        {
            value = parsed;
            return true;
        }

        error = BadRequest($"{key} is not a valid {typeof(TEnum).Name} value.");
        return false;
    }

    private static bool TryParseBool(
        IQueryCollection query, string key, out bool? value, out IResult error, bool? defaultValue = null)
    {
        value = defaultValue;
        error = Results.BadRequest();
        var raw = NullWhenEmpty(query[key]);
        if (raw is null) return true;
        if (bool.TryParse(raw, out var parsed))
        {
            value = parsed;
            return true;
        }

        error = BadRequest($"{key} must be 'true' or 'false'.");
        return false;
    }

    private static bool TryParseInt(
        IQueryCollection query, string key, out int value, out IResult error, int defaultValue = 0)
    {
        value = defaultValue;
        error = Results.BadRequest();
        var raw = NullWhenEmpty(query[key]);
        if (raw is null) return true;
        if (int.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            value = parsed;
            return true;
        }

        error = BadRequest($"{key} must be an integer.");
        return false;
    }

    private static bool TryParseDateTimeOffset(
        IQueryCollection query, string key, out DateTimeOffset? value, out IResult error)
    {
        value = null;
        error = Results.BadRequest();
        var raw = NullWhenEmpty(query[key]);
        if (raw is null) return true;
        if (DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed))
        {
            value = parsed;
            return true;
        }

        error = BadRequest($"{key} must be an ISO-8601 timestamp.");
        return false;
    }

    private static IResult BadRequest(string message)
        => Results.BadRequest(new { error = message });

    private sealed class CompositeEndpointConventionBuilder(params IEndpointConventionBuilder[] inner)
        : IEndpointConventionBuilder
    {
        public void Add(Action<EndpointBuilder> convention)
        {
            foreach (var builder in inner)
                builder.Add(convention);
        }
    }
}
