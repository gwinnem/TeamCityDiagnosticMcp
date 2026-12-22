namespace TeamCityDiagnosticMcp.Core;

/// <summary>Operational bounds (spec section 4). Values may only be lowered below the hard maximum.</summary>
public sealed record LimitsOptions
{
    /// <summary>Hard maximum number of items per page.</summary>
    public const int PageSizeHardMax = 100;

    /// <summary>Hard maximum for log lines per call.</summary>
    public const int MaxLogLinesHardMax = 500;

    /// <summary>Hard maximum MCP response size in bytes.</summary>
    public const int MaxResponseBytesHardMax = 262144;

    /// <summary>Hard maximum upstream body size in bytes.</summary>
    public const int MaxUpstreamBodyBytesHardMax = 8388608;

    /// <summary>Hard maximum per-request HTTP timeout in seconds.</summary>
    public const int HttpTimeoutSecondsHardMax = 60;

    /// <summary>Hard maximum retry count.</summary>
    public const int MaxRetriesHardMax = 2;

    /// <summary>Hard maximum concurrent upstream requests.</summary>
    public const int MaxConcurrentRequestsHardMax = 8;

    /// <summary>Hard maximum total operation time in seconds.</summary>
    public const int OperationTimeoutSecondsHardMax = 120;

    /// <summary>Hard maximum cursor lifetime in minutes.</summary>
    public const int MaxCursorAgeMinutesHardMax = 15;

    /// <summary>Hard maximum number of builds scanned for diagnostic history.</summary>
    public const int MaxDiagnosticHistoryBuildsHardMax = 100;

    /// <summary>Maximum characters retained per individual log line (SEC-030).</summary>
    public const int MaxLineChars = 4000;

    /// <summary>Default page size.</summary>
    public int PageSize { get; init; } = 20;

    /// <summary>Default and maximum log lines per call.</summary>
    public int MaxLogLines { get; init; } = MaxLogLinesHardMax;

    /// <summary>Maximum serialized response size in bytes.</summary>
    public int MaxResponseBytes { get; init; } = MaxResponseBytesHardMax;

    /// <summary>Maximum upstream body bytes read per request.</summary>
    public int MaxUpstreamBodyBytes { get; init; } = MaxUpstreamBodyBytesHardMax;

    /// <summary>Per-request HTTP timeout in seconds.</summary>
    public int HttpTimeoutSeconds { get; init; } = 30;

    /// <summary>Maximum retries for idempotent transient reads.</summary>
    public int MaxRetries { get; init; } = MaxRetriesHardMax;

    /// <summary>Maximum concurrent upstream requests.</summary>
    public int MaxConcurrentRequests { get; init; } = 4;

    /// <summary>Total deadline for one tool call in seconds.</summary>
    public int OperationTimeoutSeconds { get; init; } = OperationTimeoutSecondsHardMax;

    /// <summary>Cursor lifetime in minutes.</summary>
    public int MaxCursorAgeMinutes { get; init; } = MaxCursorAgeMinutesHardMax;

    /// <summary>Maximum builds considered for bounded history analysis.</summary>
    public int MaxDiagnosticHistoryBuilds { get; init; } = 20;

    /// <summary>Default limits as specified.</summary>
    public static LimitsOptions Defaults { get; } = new();

    /// <summary>Descriptor table used by the configuration loader: key, hard maximum, setter.</summary>
    internal static readonly (string Key, int HardMax, Func<LimitsOptions, int, LimitsOptions> Apply)[] Descriptors =
    {
        (nameof(PageSize), PageSizeHardMax, (o, v) => o with { PageSize = v }),
        (nameof(MaxLogLines), MaxLogLinesHardMax, (o, v) => o with { MaxLogLines = v }),
        (nameof(MaxResponseBytes), MaxResponseBytesHardMax, (o, v) => o with { MaxResponseBytes = v }),
        (nameof(MaxUpstreamBodyBytes), MaxUpstreamBodyBytesHardMax, (o, v) => o with { MaxUpstreamBodyBytes = v }),
        (nameof(HttpTimeoutSeconds), HttpTimeoutSecondsHardMax, (o, v) => o with { HttpTimeoutSeconds = v }),
        (nameof(MaxRetries), MaxRetriesHardMax, (o, v) => o with { MaxRetries = v }),
        (nameof(MaxConcurrentRequests), MaxConcurrentRequestsHardMax, (o, v) => o with { MaxConcurrentRequests = v }),
        (nameof(OperationTimeoutSeconds), OperationTimeoutSecondsHardMax, (o, v) => o with { OperationTimeoutSeconds = v }),
        (nameof(MaxCursorAgeMinutes), MaxCursorAgeMinutesHardMax, (o, v) => o with { MaxCursorAgeMinutes = v }),
        (nameof(MaxDiagnosticHistoryBuilds), MaxDiagnosticHistoryBuildsHardMax, (o, v) => o with { MaxDiagnosticHistoryBuilds = v })
    };
}
