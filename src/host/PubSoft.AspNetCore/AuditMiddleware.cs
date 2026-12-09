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
            // The W3C trace id is the join key into tracing/CDC streams; fall back to the
            // request correlation id when no ambient Activity exists.
            Activity.Current?.TraceId.ToHexString() ?? context.TraceIdentifier));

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
                            Actor = GetActor(services)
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
