using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;

namespace PubSoft.Auditing;

/// <summary>
/// Runs one non-HTTP operation inside an initialized audit unit of work. The caller owns the
/// surrounding DI scope; this executor owns audit initialization, failure marking, finalization,
/// and the snapshot write before control returns to the transport/job adapter.
/// </summary>
/// <remarks>
/// The executor deliberately does not activate a SaveChanges boundary or make audit transactional
/// with business state. Snapshots remain change-intent evidence under the same honesty boundary as
/// HTTP request auditing. The body must not finalize the ambient scope itself.
/// </remarks>
public sealed class AuditOperationExecutor
{
    private readonly IAuditScope _auditScope;
    private readonly IAuditSnapshotSink _snapshotSink;
    private readonly AuditOperationExecutorOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AuditOperationExecutor>? _logger;

    /// <summary>Creates the executor over the current scoped audit services.</summary>
    public AuditOperationExecutor(
        IAuditScope auditScope,
        IAuditSnapshotSink snapshotSink,
        AuditOperationExecutorOptions? options = null,
        TimeProvider? timeProvider = null,
        ILogger<AuditOperationExecutor>? logger = null)
    {
        _auditScope = auditScope ?? throw new ArgumentNullException(nameof(auditScope));
        _snapshotSink = snapshotSink ?? throw new ArgumentNullException(nameof(snapshotSink));
        _options = (options ?? new AuditOperationExecutorOptions()).CloneAndValidate();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    /// <summary>Executes an operation body that returns no result.</summary>
    public Task ExecuteAsync(
        AuditOperationContext operation,
        Func<CancellationToken, Task> body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        return ExecuteAsync<object?>(operation, async token =>
        {
            await body(token).ConfigureAwait(false);
            return null;
        }, cancellationToken);
    }

    /// <summary>Executes an operation body and returns its result.</summary>
    public async Task<T> ExecuteAsync<T>(
        AuditOperationContext operation,
        Func<CancellationToken, Task<T>> body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(body);

        // Initialization failures are composition faults, not transient audit-write failures:
        // fail before the business body performs side effects.
        _auditScope.Initialize(new AuditRequestContext(
            _timeProvider.GetUtcNow(),
            HttpMethod: null,
            RequestPath: null,
            Actor: operation.Actor,
            TraceId: operation.TraceId)
        {
            EntryPoint = operation.EntryPoint,
            OperationName = operation.OperationName,
            CorrelationId = operation.CorrelationId
        });
        if (_options.AlwaysEmitOperationAudit)
            _auditScope.RequireRow();

        var success = false;
        T? result = default;
        Exception? bodyError = null;
        try
        {
            result = await body(cancellationToken).ConfigureAwait(false);
            success = true;
        }
        catch (Exception exception)
        {
            bodyError = exception;
            TryMarkFailure(exception);
        }

        await FinalizeAndWriteAsync(success, preserveBusinessError: bodyError is not null).ConfigureAwait(false);
        if (bodyError is not null)
        {
            ExceptionDispatchInfo.Capture(bodyError).Throw();
            throw bodyError; // unreachable - keeps definite-assignment analysis simple
        }

        return result!;
    }

    private void TryMarkFailure(Exception exception)
    {
        try
        {
            _auditScope.MarkFailure(exception is OperationCanceledException ? "OperationCanceled" : "OperationFailed");
        }
        catch (Exception markException)
        {
            _logger?.LogWarning(
                "Audit failure marking failed ({ExceptionType}).",
                markException.GetType().Name);
        }
    }

    private async Task FinalizeAndWriteAsync(bool success, bool preserveBusinessError)
    {
        try
        {
            var snapshot = _auditScope.Finalize(success, statusCode: 0);
            if (snapshot is not null)
                await _snapshotSink.WriteAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // A strict sink failure may replace a successful business outcome only by explicit opt-in.
            // When the body already failed, the original business exception wins: it is the failure the
            // transport/retry machinery must classify, and the audit loss is still logged.
            if (_options.SinkFailureMode == AuditSinkFailureMode.FailOperation && !preserveBusinessError)
                throw;

            _logger?.LogWarning(
                "Audit operation finalization failed ({ExceptionType}).",
                exception.GetType().Name);
        }
    }
}
