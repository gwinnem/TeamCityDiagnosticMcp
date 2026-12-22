namespace TeamCityDiagnosticMcp.Core;

/// <summary>Stable, outward-facing error codes (spec section 8).</summary>
public enum ErrorCode
{
    /// <summary>The caller supplied invalid input.</summary>
    InvalidInput,

    /// <summary>The resource does not exist or is outside the configured scope (indistinguishable).</summary>
    NotFound,

    /// <summary>TeamCity rejected the configured credentials.</summary>
    Unauthenticated,

    /// <summary>TeamCity denied access to a permitted resource.</summary>
    Forbidden,

    /// <summary>TeamCity is unreachable or returned an unusable response.</summary>
    UpstreamUnavailable,

    /// <summary>A request or the whole operation exceeded its deadline.</summary>
    Timeout,

    /// <summary>A configured bound (bytes, items, pages, cursor lifetime) was exceeded.</summary>
    LimitExceeded,

    /// <summary>The TeamCity installation does not support a required capability.</summary>
    UnsupportedCapability,

    /// <summary>An unexpected internal failure; details are never disclosed.</summary>
    InternalError
}

/// <summary>Maps <see cref="ErrorCode"/> values to their stable wire strings.</summary>
public static class ErrorCodeExtensions
{
    /// <summary>Returns the stable upper-case wire representation of the code.</summary>
    /// <param name="code">The error code.</param>
    /// <returns>For example <c>NOT_FOUND</c>.</returns>
    public static string ToWire(this ErrorCode code) => code switch
    {
        ErrorCode.InvalidInput => "INVALID_INPUT",
        ErrorCode.NotFound => "NOT_FOUND",
        ErrorCode.Unauthenticated => "UNAUTHENTICATED",
        ErrorCode.Forbidden => "FORBIDDEN",
        ErrorCode.UpstreamUnavailable => "UPSTREAM_UNAVAILABLE",
        ErrorCode.Timeout => "TIMEOUT",
        ErrorCode.LimitExceeded => "LIMIT_EXCEEDED",
        ErrorCode.UnsupportedCapability => "UNSUPPORTED_CAPABILITY",
        _ => "INTERNAL_ERROR"
    };
}

/// <summary>
/// An expected, sanitized failure that is converted to an error envelope.
/// Messages MUST NOT contain upstream payloads, secrets or foreign identifiers.
/// </summary>
public sealed class DiagnosticException : Exception
{
    /// <summary>The neutral message used for missing, unauthorized and out-of-scope resources (SEC-043).</summary>
    public const string NeutralNotFoundMessage = "The requested resource was not found or is outside the configured scope.";

    /// <summary>Creates a new exception.</summary>
    /// <param name="code">Stable error code.</param>
    /// <param name="message">Sanitized, caller-safe message.</param>
    /// <param name="retryable">Whether retrying may succeed.</param>
    /// <param name="retryAfterSeconds">Suggested wait before retrying.</param>
    /// <param name="inner">Optional inner exception (never serialized).</param>
    public DiagnosticException(ErrorCode code, string message, bool retryable = false, int? retryAfterSeconds = null, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
        Retryable = retryable;
        RetryAfterSeconds = retryAfterSeconds;
    }

    /// <summary>Stable error code.</summary>
    public ErrorCode Code { get; }

    /// <summary>Whether the caller may retry.</summary>
    public bool Retryable { get; }

    /// <summary>Suggested wait in seconds before retrying.</summary>
    public int? RetryAfterSeconds { get; }

    /// <summary>Creates the indistinguishable NOT_FOUND exception.</summary>
    /// <returns>A neutral not-found exception.</returns>
    public static DiagnosticException NotFound() => new(ErrorCode.NotFound, NeutralNotFoundMessage);

    /// <summary>Creates an INVALID_INPUT exception.</summary>
    /// <param name="message">Caller-safe description of the invalid input.</param>
    /// <returns>The exception.</returns>
    public static DiagnosticException Invalid(string message) => new(ErrorCode.InvalidInput, message);
}

/// <summary>Raised when startup validation fails; startup aborts without partial activation (R-006).</summary>
public sealed class StartupException : Exception
{
    /// <summary>Creates a new startup failure.</summary>
    /// <param name="message">Safe, actionable message.</param>
    public StartupException(string message) : base(message)
    {
    }
}
