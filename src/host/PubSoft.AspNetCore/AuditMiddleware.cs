using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PubSoft.Auditing;

namespace PubSoft.AspNetCore;


/// <summary>Captures request snapshots into the ambient audit scope and flushes to the sink.</summary>
public sealed class AuditMiddleware
{
    private readonly RequestDelegate _next;
    private readonly AuditMiddlewareOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the middleware.</summary>
    public AuditMiddleware(RequestDelegate next, AuditMiddlewareOptions? options = null, TimeProvider? timeProvider = null)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _options = options ?? new AuditMiddlewareOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Runs the request then writes the audit snapshot (survives client disconnects).</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        // Double-mount guard: the feature auto-mounts via IStartupFilter yet a host may also call
        // UsePubSoftAudit for ordering - a second pass must not write a duplicate audit row.
        if (!context.Items.TryAdd(typeof(AuditMiddleware), null))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var services = context.RequestServices;
        var scope = services.GetService<IAuditScope>();
        var sink = services.GetService<IAuditSnapshotSink>();
        if (scope is null || sink is null)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        scope.Initialize(new AuditRequestContext(
            _timeProvider.GetUtcNow(),
            context.Request.Method,
            context.Request.Path.Value,
            _options.CaptureClientIp && context.Connection.RemoteIpAddress is { } remoteIp
                ? IpNormalizer.Normalize(remoteIp.ToString())
                : null,
            _options.CaptureUserAgent ? context.Request.Headers.UserAgent.ToString() : null,
            GetActor(services),
            // TraceId remains W3C-only; the framework request correlation id has a separate
            // first-class field because it is not guaranteed to be W3C-shaped.
            Activity.Current?.TraceId.ToHexString())
        {
            EntryPoint = AuditEntryPoints.Http,
            CorrelationId = context.TraceIdentifier
        });

        // Excluded infrastructure paths still initialize the scope - endpoint helpers calling
        // scope methods must not hit an uninitialized cliff - but capture nothing and never
        // finalize: the probe noise is shed without a behavioral edge for misconfigured prefixes.
        if (IsExcluded(context.Request.Path.Value))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        await CaptureRequestBodyAsync(context, scope).ConfigureAwait(false);

        AuditResponseTeeStream? tee = null;
        Stream? originalResponseBody = null;
        if (scope.IsEnabled && _options.CaptureResponseBody)
        {
            originalResponseBody = context.Response.Body;
            tee = new AuditResponseTeeStream(originalResponseBody, AuditBodyCapture.ByteBudget(_options.MaxCapturedBodyLength) + 1);
            context.Response.Body = tee;
        }

        var success = false;
        try
        {
            await _next(context).ConfigureAwait(false);
            success = context.Response.StatusCode < StatusCodes.Status400BadRequest;
        }
        catch
        {
            if (scope.IsEnabled)
                scope.MarkFailure();
            throw;
        }
        finally
        {
            try
            {
                // Endpoint metadata is only routable after the pipeline ran - read it here,
                // at finalization time, where even a head-mounted instance sees the endpoint.
                if (scope.IsEnabled
                    && context.GetEndpoint()?.Metadata.GetMetadata<AuditRowRequiredAttribute>() is not null)
                    scope.RequireRow();
                ExtractResponseBody(context, scope, tee, originalResponseBody);
                var snapshot = scope.Finalize(success, context.Response.StatusCode);
                if (snapshot is not null)
                {
                    snapshot = snapshot with
                    {
                        Request = snapshot.Request with
                        {
                            ClientIp = _options.CaptureClientIp && context.Connection.RemoteIpAddress is { } lateRemoteIp
                                ? IpNormalizer.Normalize(lateRemoteIp.ToString())
                                : null,
                            Actor = GetActor(services),
                            CorrelationId = context.TraceIdentifier,
                            OperationName = context.GetEndpoint() is Microsoft.AspNetCore.Routing.RouteEndpoint routeEndpoint
                                ? routeEndpoint.RoutePattern.RawText
                                : null
                        }
                    };
                    await sink.WriteAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception exception)
            {
                services.GetService<ILogger<AuditMiddleware>>()?.LogWarning(
                    "Audit finalization failed ({ExceptionType}).",
                    exception.GetType().Name);
            }
        }
    }

    private bool IsExcluded(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return false;
        foreach (var prefix in _options.ExcludedPathPrefixes)
        {
            if (prefix.Length > 0 && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    // Capture runs before the endpoint reads the body; buffering rewinds the stream so
    // downstream model binding observes an untouched request. Every failure is swallowed:
    // capture must never break the business request.
    private async Task CaptureRequestBodyAsync(HttpContext context, IAuditScope scope)
    {
        if (!scope.IsEnabled || !_options.CaptureRequestBody)
            return;
        try
        {
            var request = context.Request;
            var hasBody = request.ContentLength is > 0
                || request.Headers.TransferEncoding.Count > 0;
            if (!hasBody)
                return;
            if (AuditBodyCapture.IsSensitivePath(request.Path.Value, _options.SensitivePathPatterns))
            {
                scope.SetRequestBody(SensitiveDataRedactor.SuppressedBody);
                return;
            }
            if (!AuditBodyCapture.IsTextualContentType(request.ContentType))
                return;

            request.EnableBuffering();
            var budget = AuditBodyCapture.ByteBudget(_options.MaxCapturedBodyLength);
            var buffer = new byte[budget + 1];
            var read = 0;
            while (read < buffer.Length)
            {
                var count = await request.Body.ReadAsync(
                    buffer.AsMemory(read, buffer.Length - read), context.RequestAborted).ConfigureAwait(false);
                if (count == 0)
                    break;
                read += count;
            }
            request.Body.Position = 0;
            var overflow = read > budget;
            var taken = Math.Min(read, budget);
            var text = new System.Text.UTF8Encoding(false, false).GetString(buffer, 0, taken);
            scope.SetRequestBody(AuditBodyCapture.ProcessCapturedText(
                text, overflow, _options.MaxCapturedBodyLength, _options.SensitiveBodyFields));
        }
        catch // pubsoft:exempt PUBSOFT041 "capture is best-effort - a failed excerpt must never break the business request"
        {
        }
    }

    // Extraction and stream restoration run ahead of finalization: the scope must be fully
    // dressed before it freezes, and post-middleware code must see the original response stream.
    private void ExtractResponseBody(HttpContext context, IAuditScope scope, AuditResponseTeeStream? tee, Stream? originalBody)
    {
        if (tee is null || originalBody is null)
            return;
        try
        {
            context.Response.Body = originalBody;
            if (tee.CapturedCount == 0)
                return;
            if (AuditBodyCapture.IsSensitivePath(context.Request.Path.Value, _options.SensitivePathPatterns))
            {
                scope.SetResponseBody(SensitiveDataRedactor.SuppressedBody);
                return;
            }
            // Compressed bytes are unreadable without decoding the stream - skipped rather
            // than stored as noise. Binary content types are not forensic excerpts either.
            if (!string.IsNullOrEmpty(context.Response.Headers.ContentEncoding))
                return;
            if (!AuditBodyCapture.IsTextualContentType(context.Response.ContentType))
                return;
            scope.SetResponseBody(AuditBodyCapture.ProcessCapturedText(
                tee.GetCapturedText(), tee.Overflowed, _options.MaxCapturedBodyLength, _options.SensitiveBodyFields));
        }
        catch // pubsoft:exempt PUBSOFT041 "capture is best-effort - a failed excerpt must never break the audit row"
        {
        }
    }

    private AuditActorContext? GetActor(IServiceProvider services)
    {
        if (!_options.CaptureActor)
            return null;

        try
        {
            return services.GetService<IAuditActorAccessor>()?.GetCurrentActor();
        }
        catch (Exception exception)
        {
            services.GetService<ILogger<AuditMiddleware>>()?.LogWarning(
                "Audit actor resolution failed ({ExceptionType}).",
                exception.GetType().Name);
            return null;
        }
    }
}
