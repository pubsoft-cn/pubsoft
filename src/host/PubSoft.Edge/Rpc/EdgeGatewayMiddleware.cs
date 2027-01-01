using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PubSoft.Security;

namespace PubSoft.Edge;


/// <summary>
/// Edge RPC gateway middleware -- single entry point dispatching <c>method</c> to <see cref="IEdgeHandler"/>.
///
/// Pipeline:
/// 1. Parse the request envelope, read scheme (default Hmac)
/// 2. Resolve the handler, check it accepts the scheme
/// 3. Authenticate per scheme:
///    - Hmac/Md5: EdgeSigner.Verify (canonical signing string)
///    - Session:  EdgeSessionManager.ValidateAsync
///    - None:     skip authentication
/// 4. Invoke the handler; response carries requestId/traceId diagnostics.
/// </summary>
public sealed class EdgeGatewayMiddleware
{
    private readonly RequestDelegate _next;
    private readonly TimeProvider _timeProvider;
    private readonly string _path;
    private readonly EdgeGatewayOptions _options;

    /// <summary>Creates the middleware.</summary>
    public EdgeGatewayMiddleware(RequestDelegate next, string path, IOptions<EdgeGatewayOptions>? options = null, TimeProvider? timeProvider = null)
    {
        _next = next;
        _path = path.TrimEnd('/');
        _options = options?.Value ?? new EdgeGatewayOptions();
        _options.Validate();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Routes the request through the edge pipeline.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        if (!HttpMethods.IsPost(context.Request.Method)
            || !EdgePathMatcher.TryMatch(context.Request.Path.Value, _path, _options.EnablePseudoPaths, out var pseudoMethod))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var logger = context.RequestServices.GetService<ILogger<EdgeGatewayMiddleware>>();
        var handlerRegistry = context.RequestServices.GetRequiredService<EdgeHandlerRegistry>();
        var signKeyProvider = context.RequestServices.GetService<IEdgeSignKeyProvider>();

        // Reuse the envelope parsed by the rate-limit middleware when present; otherwise
        // read it here with the configured size cap. The declared-length fast path runs
        // either way - rate limiting is an optional pipeline component, so this middleware
        // must be able to enforce the cap independently.
        if (context.Request.ContentLength > _options.MaxEnvelopeBytes)
        {
            await WriteResponseAsync(context, null, EdgeRpcResponse.ErrorWithSub(
                EdgeErrorCodes.PayloadTooLarge, "request envelope exceeds the configured maximum size", EdgeSubCodes.PayloadTooLarge)).ConfigureAwait(false);
            return;
        }

        EdgeRpcRequest? request;
        if (context.Items.TryGetValue(EdgeEnvelopeReader.ParsedRequestItemKey, out var cached)
            && cached is EdgeRpcRequest parsed)
        {
            request = parsed;
        }
        else
        {
            context.Request.EnableBuffering();
            var bytes = await EdgeEnvelopeReader.ReadBoundedAsync(
                context.Request.Body, _options.MaxEnvelopeBytes, context.RequestAborted).ConfigureAwait(false);
            if (bytes is null)
            {
                await WriteResponseAsync(context, null, EdgeRpcResponse.ErrorWithSub(
                    EdgeErrorCodes.PayloadTooLarge, "request envelope exceeds the configured maximum size", EdgeSubCodes.PayloadTooLarge)).ConfigureAwait(false);
                return;
            }

            try
            {
                request = JsonSerializer.Deserialize<EdgeRpcRequest>(bytes, EdgeJsonOptions.Default);
            }
            catch (JsonException)
            {
                await WriteResponseAsync(context, null, EdgeError.BadRequest("malformed request envelope", EdgeSubCodes.MalformedEnvelope)).ConfigureAwait(false);
                return;
            }
        }

        // Pseudo-path: the path tail is authoritative for dispatch (doc and wire agree).
        if (request is not null && pseudoMethod is not null)
            request.Method = pseudoMethod;

        if (request is null || string.IsNullOrWhiteSpace(request.Method))
        {
            await WriteResponseAsync(context, request, EdgeError.BadRequest("method is required", EdgeSubCodes.MissingMethod)).ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(request.ClientId))
        {
            await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.BadRequest, "clientId is required", EdgeSubCodes.MissingClientId)).ConfigureAwait(false);
            return;
        }

        // Timestamp tolerance - signature schemes only, replay hardening.
        if (_options.TimestampToleranceSeconds > 0
            && request.Scheme is EdgeAuthScheme.Hmac or EdgeAuthScheme.Md5)
        {
            var skew = Math.Abs(_timeProvider.GetUtcNow().ToUnixTimeMilliseconds() - request.Timestamp);
            if (skew > _options.TimestampToleranceSeconds * 1000L)
            {
                await WriteResponseAsync(context, request,
                    EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.BadRequest, "timestamp outside accepted window", EdgeSubCodes.InvalidTimestamp)).ConfigureAwait(false);
                return;
            }
        }

        if (!handlerRegistry.TryGetHandler(request.Method, out var handler))
        {
            await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.NotFound, $"method not found: {request.Method}", EdgeSubCodes.MethodNotFound)).ConfigureAwait(false);
            return;
        }

        // Client-policy admission: the target contract is an explicit per-client allowed-scheme
        // set. The effective admission surface is client policy ∩ handler declaration; neither
        // side alone is sufficient. When only the legacy single-pin provider exists, preserve its
        // migration semantics. MD5 always requires explicit client-side allowance.
        EdgeClientPolicy? clientPolicy = null;
        var clientPolicyProvider = context.RequestServices.GetService<IEdgeClientPolicyProvider>();
        if (clientPolicyProvider is not null)
        {
            clientPolicy = clientPolicyProvider.GetClientPolicy(request.ClientId);
            if (clientPolicy is null)
            {
                if (_options.UnknownClientBehavior == EdgeUnknownClientBehavior.Reject)
                {
                    await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.Unauthorized,
                        "clientId is not registered", EdgeSubCodes.ClientNotConfigured)).ConfigureAwait(false);
                    return;
                }
                if (request.Scheme == EdgeAuthScheme.Md5)
                {
                    await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.Unauthorized,
                        "scheme=md5 requires an explicit per-client policy allowance", EdgeSubCodes.SchemeNotAccepted)).ConfigureAwait(false);
                    return;
                }
                logger?.LogWarning(
                    "Edge clientId {ClientId} is not registered; LegacyOpen migration mode admitted scheme {Scheme}. Inventory the client and switch UnknownClientBehavior to Reject.",
                    request.ClientId, request.Scheme);
            }
            else
            {
                var allowedSchemes = clientPolicy.AllowedSchemes;
                if (!clientPolicy.Enabled || allowedSchemes is null || allowedSchemes.Count == 0 || !allowedSchemes.Contains(request.Scheme))
                {
                    await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.Unauthorized,
                        "clientId is disabled or does not accept this scheme", EdgeSubCodes.SchemeNotAccepted)).ConfigureAwait(false);
                    return;
                }
            }
        }
        else
        {
            // Per-client scheme pinning (registered clients cannot downgrade to a weaker scheme).
            // MD5 is a legacy compatibility scheme and requires an explicit per-client pin even when
            // other schemes remain unpinned; absence of policy must not silently enable it.
            var schemePolicy = context.RequestServices.GetService<IEdgeSchemePolicy>();
            var allowedScheme = schemePolicy?.GetAllowedScheme(request.ClientId);
            if (request.Scheme == EdgeAuthScheme.Md5 && allowedScheme != EdgeAuthScheme.Md5)
            {
                await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.Unauthorized,
                    "scheme=md5 requires an explicit per-client policy pin", EdgeSubCodes.SchemeNotAccepted)).ConfigureAwait(false);
                return;
            }
            if (allowedScheme.HasValue && request.Scheme != allowedScheme.Value)
            {
                await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.Unauthorized,
                    $"clientId={request.ClientId} only accepts scheme={allowedScheme.Value}", EdgeSubCodes.SchemeNotAccepted)).ConfigureAwait(false);
                return;
            }
        }

        var handlerSchemes = GetHandlerSchemes(handler);
        if (!handlerSchemes.Contains(request.Scheme))
        {
            await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.Unauthorized,
                $"method does not accept scheme={request.Scheme}", EdgeSubCodes.SchemeNotAccepted)).ConfigureAwait(false);
            return;
        }

        // Authentication
        EdgeContext edgeContext;
        try
        {
            edgeContext = await AuthenticateAsync(context, request, signKeyProvider, logger, _timeProvider, _options.TimestampToleranceSeconds, clientPolicy).ConfigureAwait(false);
            if (!edgeContext.IsVerified && request.Scheme != EdgeAuthScheme.None)
            {
                // Failure response was already written by AuthenticateAsync.
                return;
            }
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Edge authentication error: {Method}", request.Method);
            await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.Unauthorized, "Authentication error", EdgeSubCodes.AuthError)).ConfigureAwait(false);
            return;
        }

        // Dispatch
        try
        {
            var response = await handler.ExecuteAsync(request, edgeContext, context.RequestAborted).ConfigureAwait(false);
            await WriteResponseAsync(context, request, response).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Edge handler error: {Method}", request.Method);
            await WriteResponseAsync(context, request, EdgeError.InternalError("Internal error")).ConfigureAwait(false);
        }
    }

    private static async Task<EdgeContext> AuthenticateAsync(
        HttpContext context, EdgeRpcRequest request,
        IEdgeSignKeyProvider? signKeyProvider, ILogger? logger,
        TimeProvider? timeProvider = null, long timestampToleranceSeconds = 0,
        EdgeClientPolicy? clientPolicy = null)
    {
        var baseContext = new EdgeContext
        {
            HttpContext = context,
            Scheme = request.Scheme,
            ClientId = request.ClientId,
            RequestId = request.RequestId,
        };

        switch (request.Scheme)
        {
            case EdgeAuthScheme.None:
                return baseContext with { IsVerified = true };

            case EdgeAuthScheme.Hmac:
            case EdgeAuthScheme.Md5:
                return await AuthenticateSignatureAsync(context, request, signKeyProvider, baseContext, logger, timeProvider ?? TimeProvider.System, timestampToleranceSeconds, clientPolicy).ConfigureAwait(false);

            case EdgeAuthScheme.Session:
                return await AuthenticateSessionAsync(context, request, baseContext, logger).ConfigureAwait(false);

            default:
                await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.Unauthorized, $"Unknown scheme: {request.Scheme}", EdgeSubCodes.UnknownScheme)).ConfigureAwait(false);
                return baseContext with { IsVerified = false };
        }
    }

    private static async Task<EdgeContext> AuthenticateSignatureAsync(
        HttpContext context, EdgeRpcRequest request,
        IEdgeSignKeyProvider? signKeyProvider, EdgeContext baseContext, ILogger? logger,
        TimeProvider timeProvider, long timestampToleranceSeconds, EdgeClientPolicy? clientPolicy)
    {
        string? secretKey;
        var showSignDebug = false;
        if (clientPolicy is not null)
        {
            // Once a client registration is authoritative, its key axis is authoritative too:
            // absence of key material must fail closed rather than fall through to a stale
            // secondary key provider.
            secretKey = clientPolicy.SecretKey;
        }
        else
        {
            if (signKeyProvider is null)
            {
                logger?.LogError("IEdgeSignKeyProvider not registered");
                await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.InternalError, "Signing service not configured", EdgeSubCodes.SignServiceNotConfigured)).ConfigureAwait(false);
                return baseContext with { IsVerified = false };
            }
            secretKey = signKeyProvider.GetSecretKey(request.ClientId);
            showSignDebug = signKeyProvider.ShowSignDebug;
        }

        if (string.IsNullOrEmpty(secretKey))
        {
            await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.Unauthorized, $"clientId not configured: {request.ClientId}", EdgeSubCodes.ClientNotConfigured)).ConfigureAwait(false);
            return baseContext with { IsVerified = false };
        }

        // Replay hardening: the nonce is inside the signed payload, so once consumed it
        // cannot be replayed within the timestamp window. Fail-closed - signature schemes
        // require a nonce and a registered INonceStore. Presence is structural and checked
        // before verification; consumption stays after it so only authenticated requests
        // can burn a nonce.
        if (string.IsNullOrWhiteSpace(request.Nonce))
        {
            await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.Unauthorized, "nonce is required for signature schemes", EdgeSubCodes.MissingNonce)).ConfigureAwait(false);
            return baseContext with { IsVerified = false };
        }

        var result = EdgeSigner.Verify(request, secretKey);
        if (!result.Success)
        {
            var msg = showSignDebug && result.SignPayload is not null
                ? $"{result.ErrorMessage}, signing payload: {result.SignPayload}"
                : result.ErrorMessage ?? "Signature verification failed";
            await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.Unauthorized, msg, EdgeSubCodes.InvalidSignature)).ConfigureAwait(false);
            return baseContext with { IsVerified = false };
        }
        var nonceStore = context.RequestServices.GetService<INonceStore>();
        if (nonceStore is null)
        {
            logger?.LogError("INonceStore not registered - signature authentication is fail-closed without replay protection");
            await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.InternalError, "Nonce store not configured", EdgeSubCodes.NonceStoreNotConfigured)).ConfigureAwait(false);
            return baseContext with { IsVerified = false };
        }
        var nonceTtl = TimeSpan.FromSeconds(Math.Max(2 * timestampToleranceSeconds, 600));
        var consumed = await nonceStore.TryUseAsync(
            $"edge-sign:{request.ClientId}", request.Nonce,
            timeProvider.GetUtcNow().Add(nonceTtl), context.RequestAborted).ConfigureAwait(false);
        if (!consumed)
        {
            await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.Unauthorized, "nonce already consumed - replay rejected", EdgeSubCodes.NonceReused)).ConfigureAwait(false);
            return baseContext with { IsVerified = false };
        }

        return baseContext with { IsVerified = true };
    }

    private static async Task<EdgeContext> AuthenticateSessionAsync(
        HttpContext context, EdgeRpcRequest request, EdgeContext baseContext, ILogger? logger)
    {
        var sessionManager = context.RequestServices.GetService<EdgeSessionManager>();
        if (sessionManager is null)
        {
            logger?.LogError("EdgeSessionManager not registered");
            await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.InternalError, "Session service not configured", EdgeSubCodes.SessionServiceNotConfigured)).ConfigureAwait(false);
            return baseContext with { IsVerified = false };
        }

        if (string.IsNullOrEmpty(request.Credential))
        {
            await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.Unauthorized, "credential (sessionKey) is required", EdgeSubCodes.MissingSessionKey)).ConfigureAwait(false);
            return baseContext with { IsVerified = false };
        }

        var session = await sessionManager.ValidateAsync(request.Credential, ct: context.RequestAborted).ConfigureAwait(false);
        if (session is null)
        {
            await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.Unauthorized, "sessionKey expired or does not exist", EdgeSubCodes.SessionInvalid)).ConfigureAwait(false);
            return baseContext with { IsVerified = false };
        }
        if (!string.Equals(session.ClientId, request.ClientId, StringComparison.Ordinal))
        {
            await WriteResponseAsync(context, request, EdgeRpcResponse.ErrorWithSub(EdgeErrorCodes.Unauthorized, "sessionKey belongs to a different clientId", EdgeSubCodes.SessionClientMismatch)).ConfigureAwait(false);
            return baseContext with { IsVerified = false };
        }

        return baseContext with { IsVerified = true, Session = session };
    }

    /// <summary>Handler-accepted schemes -- attribute wins over the interface property.</summary>
    private static EdgeAuthScheme[] GetHandlerSchemes(IEdgeHandler handler)
    {
        return handler.GetType().GetCustomAttribute<EdgeSchemeAttribute>()?.Schemes ?? handler.Schemes;
    }

    private static async Task WriteResponseAsync(HttpContext context, EdgeRpcRequest? request, EdgeRpcResponse response)
    {
        if (context.Response.HasStarted)
            return;

        if (request is not null)
            response = response.WithDiagnostics(request);

        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.StatusCode = 200;
        await JsonSerializer.SerializeAsync(context.Response.Body, response, EdgeJsonOptions.Default, context.RequestAborted).ConfigureAwait(false);
    }
}
