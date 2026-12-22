using System.Text.Json;
using System.Text.Json.Serialization;

namespace TeamCityDiagnosticMcp.Core;

/// <summary>Completeness of a result (spec section 8, AC-DIAG-008).</summary>
public enum CompletenessState
{
    /// <summary>All requested evidence was retrieved.</summary>
    Complete,

    /// <summary>Some evidence is missing, truncated or still changing.</summary>
    Partial,

    /// <summary>The evidence could not be obtained.</summary>
    Unavailable,

    /// <summary>The question does not apply (for example failures of a successful build).</summary>
    NotApplicable
}

/// <summary>Provenance of a result.</summary>
/// <param name="ServerAlias">Alias of the single configured TeamCity server.</param>
/// <param name="ConfigurationId">Canonical build configuration ID, when applicable.</param>
/// <param name="BuildId">Build ID, when applicable.</param>
/// <param name="Url">Validated TeamCity UI URL, when applicable.</param>
public sealed record SourceInfo(string ServerAlias, string? ConfigurationId = null, long? BuildId = null, string? Url = null);

/// <summary>Completeness block of the success envelope.</summary>
/// <param name="State">Completeness state.</param>
/// <param name="Truncated">Whether output was truncated by a bound.</param>
/// <param name="NextCursor">Opaque continuation cursor, if more data exists.</param>
/// <param name="UnavailableFields">Fields that could not be provided.</param>
public sealed record CompletenessInfo(CompletenessState State, bool Truncated, string? NextCursor, IReadOnlyList<string> UnavailableFields);

/// <summary>Success envelope returned by every tool.</summary>
/// <param name="SchemaVersion">Always <c>"1"</c>.</param>
/// <param name="Data">Tool specific payload.</param>
/// <param name="Source">Provenance.</param>
/// <param name="Completeness">Completeness information.</param>
/// <param name="Warnings">Caller-visible warnings.</param>
/// <param name="CorrelationId">Per-call correlation identifier.</param>
public sealed record SuccessEnvelope(
    string SchemaVersion,
    object? Data,
    SourceInfo Source,
    CompletenessInfo Completeness,
    IReadOnlyList<string> Warnings,
    string CorrelationId);

/// <summary>Error body of the error envelope.</summary>
/// <param name="Code">Stable wire code.</param>
/// <param name="Message">Sanitized message.</param>
/// <param name="Retryable">Whether a retry may succeed.</param>
/// <param name="RetryAfterSeconds">Optional wait before retry.</param>
public sealed record ErrorBody(string Code, string Message, bool Retryable, int? RetryAfterSeconds);

/// <summary>Error envelope returned instead of raw errors, stack traces or TeamCity JSON.</summary>
/// <param name="SchemaVersion">Always <c>"1"</c>.</param>
/// <param name="Error">Error details.</param>
/// <param name="CorrelationId">Per-call correlation identifier.</param>
public sealed record ErrorEnvelope(string SchemaVersion, ErrorBody Error, string CorrelationId);

/// <summary>Result produced by a service before it is wrapped into an envelope.</summary>
/// <param name="Data">Payload.</param>
/// <param name="Source">Provenance.</param>
/// <param name="Completeness">Completeness information.</param>
/// <param name="Warnings">Warnings.</param>
public sealed record ToolResult(object? Data, SourceInfo Source, CompletenessInfo Completeness, IReadOnlyList<string> Warnings);

/// <summary>Factory helpers for <see cref="CompletenessInfo"/>.</summary>
public static class CompletenessFactory
{
    /// <summary>Complete, not truncated.</summary>
    /// <returns>A complete result marker.</returns>
    public static CompletenessInfo Complete() => new(CompletenessState.Complete, false, null, Array.Empty<string>());

    /// <summary>Creates a completeness block.</summary>
    /// <param name="state">State.</param>
    /// <param name="truncated">Whether truncated.</param>
    /// <param name="nextCursor">Continuation cursor.</param>
    /// <param name="unavailable">Unavailable fields.</param>
    /// <returns>The completeness block.</returns>
    public static CompletenessInfo Create(CompletenessState state, bool truncated = false, string? nextCursor = null, IReadOnlyList<string>? unavailable = null)
        => new(state, truncated, nextCursor, unavailable ?? Array.Empty<string>());
}

/// <summary>Shared JSON serializer options (camelCase, enums as strings, nulls omitted).</summary>
public static class JsonDefaults
{
    /// <summary>Options used for all MCP output.</summary>
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
