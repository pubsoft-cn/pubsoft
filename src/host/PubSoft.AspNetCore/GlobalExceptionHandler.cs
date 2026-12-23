using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using PubSoft.Core;

namespace PubSoft.AspNetCore;


/// <summary><see cref="IExceptionHandler"/> mapping exceptions to status-coded JSON responses.</summary>
public sealed class GlobalExceptionHandler : IExceptionHandler
{
    private static readonly JsonSerializerOptions ErrorJsonOptions = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly GlobalExceptionHandlerOptions _options;
    private readonly ILogger<GlobalExceptionHandler> _logger;

    /// <summary>Creates the handler.</summary>
    public GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger, GlobalExceptionHandlerOptions? options = null)
    {
        _logger = logger;
        _options = options ?? new();
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (statusCode, message) = Resolve(exception);
        if (statusCode >= 500)
            _logger.LogError(exception, "Unhandled exception: {Message}", exception.Message);

        httpContext.Response.StatusCode = statusCode;
        httpContext.Response.ContentType = "application/json; charset=utf-8";
        var errorCode = exception is DomainException { Code: { } machineCode } ? machineCode : null;
        await httpContext.Response.WriteAsync(JsonSerializer.Serialize(
            new
            {
                code = statusCode,
                message,
                traceId = httpContext.TraceIdentifier,
                errorCode,
            },
            ErrorJsonOptions), cancellationToken).ConfigureAwait(false);
        return true;
    }

    private (int StatusCode, string Message) Resolve(Exception exception)
    {
        foreach (var (type, code) in _options.CustomMappings)
            if (type.IsInstanceOfType(exception))
                return (code, SafeMessage(code));
        return exception switch
        {
            DomainException domainException => (domainException.StatusCode is >= 400 and <= 499
                ? domainException.StatusCode
                : _options.DomainExceptionStatusCode, exception.Message),
            ArgumentException => (_options.ArgumentExceptionStatusCode, SafeMessage(_options.ArgumentExceptionStatusCode)),
            InvalidOperationException => (_options.InvalidOperationExceptionStatusCode, SafeMessage(_options.InvalidOperationExceptionStatusCode)),
            UnauthorizedAccessException => (_options.UnauthorizedAccessStatusCode, _options.UnauthorizedMessage),
            KeyNotFoundException => (_options.KeyNotFoundStatusCode, SafeMessage(_options.KeyNotFoundStatusCode)),
            _ => (_options.DefaultStatusCode, _options.DefaultMessage),
        };
    }

    private string SafeMessage(int statusCode)
    {
        if (statusCode == StatusCodes.Status401Unauthorized)
            return _options.UnauthorizedMessage;
        if (statusCode >= 500)
            return _options.DefaultMessage;
        return statusCode == StatusCodes.Status404NotFound ? "not found" : "invalid request";
    }
}
