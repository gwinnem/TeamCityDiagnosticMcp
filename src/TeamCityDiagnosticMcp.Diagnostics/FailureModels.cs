using TeamCityDiagnosticMcp.Core;

namespace TeamCityDiagnosticMcp.Diagnostics;

/// <summary>Observed-evidence categories. They never assert root-cause certainty (spec section 9).</summary>
public enum FailureCategory
{
    /// <summary>Compiler diagnostics.</summary>
    Compilation,

    /// <summary>Failed tests.</summary>
    Test,

    /// <summary>Package restore or dependency failures.</summary>
    Dependency,

    /// <summary>Agent, network, disk or other infrastructure observations.</summary>
    Infrastructure,

    /// <summary>Configuration or requirement problems.</summary>
    Configuration,

    /// <summary>Timeouts.</summary>
    Timeout,

    /// <summary>Cancellation.</summary>
    Cancellation,

    /// <summary>Evidence that fits no other category.</summary>
    Unknown
}

/// <summary>How an observation was obtained.</summary>
public enum ObservationConfidence
{
    /// <summary>Taken directly from structured TeamCity data.</summary>
    Observed,

    /// <summary>Extracted from log text on a best-effort basis.</summary>
    Parsed
}

/// <summary>One observation of a failure (spec section 9). Text fields are sanitized before output.</summary>
/// <param name="Category">Observed-evidence category.</param>
/// <param name="Kind">Observation kind, for example CompilerDiagnostic or TestFailure.</param>
/// <param name="StepName">Build step name if known.</param>
/// <param name="TestName">Test name for test failures.</param>
/// <param name="ErrorCode">Compiler/NuGet/TeamCity problem code.</param>
/// <param name="Message">Message text.</param>
/// <param name="OriginalSanitizedExcerpt">Sanitized original evidence when fields cannot be fully extracted.</param>
/// <param name="File">Source file.</param>
/// <param name="Line">Line number.</param>
/// <param name="Column">Column number.</param>
/// <param name="Timestamp">Timestamp if known.</param>
/// <param name="SourceUrl">Validated TeamCity link to the evidence.</param>
/// <param name="Sequence">Position in the ordered observation list (1-based).</param>
/// <param name="Confidence">Observed or Parsed.</param>
public sealed record FailureObservation(
    FailureCategory Category,
    string Kind,
    string? StepName,
    string? TestName,
    string? ErrorCode,
    string Message,
    string? OriginalSanitizedExcerpt,
    string? File,
    int? Line,
    int? Column,
    DateTimeOffset? Timestamp,
    string? SourceUrl,
    int Sequence,
    ObservationConfidence Confidence);

/// <summary>Availability of one evidence source, so an empty list is never mistaken for success.</summary>
/// <param name="Source">buildProblems, failedTests or buildLog.</param>
/// <param name="Availability">Read, Unavailable or NotQueried.</param>
/// <param name="ObservationCount">Observations contributed.</param>
public sealed record EvidenceStatus(string Source, string Availability, int ObservationCount);
