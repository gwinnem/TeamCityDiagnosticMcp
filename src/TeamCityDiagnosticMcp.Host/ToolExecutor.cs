using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TeamCityDiagnosticMcp.Core;

namespace TeamCityDiagnosticMcp.McpHost;

/// <summary>
/// Wraps every tool call: operation deadline, correlation ID, stable envelopes, sanitization of every response
/// (fail closed), response size bound and sanitized STDERR telemetry (SEC-020, SEC-023, SEC-025, SEC-029, SEC-032, SEC-035).
/// </summary>
public sealed class ToolExecutor
{
    private const string SchemaVersion = "1";

    private readonly LimitsOptions _limits;
    private readonly ResultSanitizer _sanitizer;
    private readonly ILogger<ToolExecutor> _logger;

    /// <summary>Creates the executor.</summary>
    /// <param name="limits">Limits.</param>
    /// <param name="sanitizer">Result sanitizer.</param>
    /// <param name="logger">Logger writing to STDERR.</param>
    public ToolExecutor(LimitsOptions limits, ResultSanitizer sanitizer, ILogger<ToolExecutor> logger)
    {
        _limits = limits;
        _sanitizer = sanitizer;
        _logger = logger;
    }

    /// <summary>Runs a tool action and returns the serialized envelope. Never throws except for caller cancellation.</summary>
    /// <param name="toolName">Registered tool name (for telemetry).</param>
    /// <param name="action">The tool operation.</param>
    /// <param name="cancellationToken">Caller cancellation.</param>
    /// <returns>JSON text of a success or error envelope.</returns>
    public async Task<string> ExecuteAsync(string toolName, Func<CancellationToken, Task<ToolResult>> action, CancellationToken cancellationToken)
    {
        var correlationId = Guid.NewGuid().ToString("N");
        var stopwatch = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(Math.Min(_limits.OperationTimeoutSeconds, LimitsOptions.OperationTimeoutSecondsHardMax)));

        string json;
        var status = "ok";
        string? code = null;
        try
        {
            var result = await action(deadline.Token).ConfigureAwait(false);
            json = Serialize(new SuccessEnvelope(SchemaVersion, result.Data, result.Source, result.Completeness, result.Warnings, correlationId), correlationId);
            if (Encoding.UTF8.GetByteCount(json) > _limits.MaxResponseBytes)
            {
                status = "error";
                code = ErrorCode.LimitExceeded.ToWire();
                json = ErrorJson(ErrorCode.LimitExceeded, "The result exceeds the maximum response size; narrow the request (smaller page, filter or maxLines).", false, null, correlationId);
            }
        }
        catch (DiagnosticException ex)
        {
            status = "error";
            code = ex.Code.ToWire();
            json = ErrorJson(ex.Code, ex.Message, ex.Retryable, ex.RetryAfterSeconds, correlationId);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            status = "error";
            code = ErrorCode.Timeout.ToWire();
            json = ErrorJson(ErrorCode.Timeout, "The operation exceeded its deadline.", true, null, correlationId);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("tool={Tool} status=cancelled durationMs={Duration} correlationId={CorrelationId}", toolName, stopwatch.ElapsedMilliseconds, correlationId);
            throw;
        }
        catch (Exception ex)
        {
            status = "error";
            code = ErrorCode.InternalError.ToWire();
            _logger.LogError("tool={Tool} unexpected failure type={ExceptionType} correlationId={CorrelationId}", toolName, ex.GetType().Name, correlationId);
            json = ErrorJson(ErrorCode.InternalError, "An internal error occurred.", false, null, correlationId);
        }

        _logger.LogInformation(
            "tool={Tool} status={Status} code={Code} durationMs={Duration} correlationId={CorrelationId}",
            toolName, status, code ?? "none", stopwatch.ElapsedMilliseconds, correlationId);
        return json;
    }

    private string ErrorJson(ErrorCode code, string message, bool retryable, int? retryAfter, string correlationId)
        => Serialize(new ErrorEnvelope(SchemaVersion, new ErrorBody(code.ToWire(), message, retryable, retryAfter), correlationId), correlationId);

    private string Serialize<T>(T envelope, string correlationId)
    {
        try
        {
            var node = JsonSerializer.SerializeToNode(envelope, JsonDefaults.Options);
            _sanitizer.Sanitize(node);
            return node?.ToJsonString(JsonDefaults.Options) ?? Fallback(correlationId);
        }
        catch (Exception)
        {
            // Fail closed: if serialization or sanitization fails, nothing unsanitized is returned.
            return Fallback(correlationId);
        }
    }

    private static string Fallback(string correlationId)
        => "{\"schemaVersion\":\"1\",\"error\":{\"code\":\"INTERNAL_ERROR\",\"message\":\"The response could not be produced safely and was withheld.\",\"retryable\":false},\"correlationId\":\"" + correlationId + "\"}";
}
