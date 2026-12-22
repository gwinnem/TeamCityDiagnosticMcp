namespace TeamCityDiagnosticMcp.Core;

/// <summary>Deterministic clock abstraction.</summary>
public interface IClock
{
    /// <summary>Current UTC time.</summary>
    DateTimeOffset UtcNow { get; }
}

/// <summary>System clock.</summary>
public sealed class SystemClock : IClock
{
    /// <inheritdoc />
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

/// <summary>Provides the activated allowlist.</summary>
public interface IAllowlistAccessor
{
    /// <summary>The active allowlist; throws until startup validation completed.</summary>
    Allowlist Current { get; }
}

/// <summary>Provides the recorded server capabilities.</summary>
public interface ICapabilityAccessor
{
    /// <summary>Recorded capabilities.</summary>
    ServerCapabilities Current { get; }
}

/// <summary>Sanitizes untrusted text: strips ANSI/control characters and redacts secrets (SEC-009, SEC-018).</summary>
public interface ILogSanitizer
{
    /// <summary>Sanitizes arbitrary text.</summary>
    /// <param name="text">Untrusted text.</param>
    /// <returns>Sanitized text.</returns>
    string SanitizeText(string? text);

    /// <summary>Bounds a line to <paramref name="maxChars"/> then sanitizes it.</summary>
    /// <param name="text">Untrusted line.</param>
    /// <param name="maxChars">Maximum characters kept.</param>
    /// <param name="truncated">Whether the line was shortened.</param>
    /// <returns>Sanitized line.</returns>
    string SanitizeLine(string? text, int maxChars, out bool truncated);
}

/// <summary>Opaque authenticated cursors bound to a query scope (SEC-047).</summary>
public interface ICursorCodec
{
    /// <summary>Encodes a cursor.</summary>
    /// <param name="scope">Query scope the cursor is bound to.</param>
    /// <param name="upperBound">Upper build-ID boundary.</param>
    /// <param name="offset">Continuation offset.</param>
    /// <returns>Opaque token.</returns>
    string Encode(CursorScope scope, long upperBound, int offset);

    /// <summary>Decodes and validates a cursor against the expected scope.</summary>
    /// <param name="token">Opaque token.</param>
    /// <param name="expected">Scope of the current request.</param>
    /// <returns>Decoded state.</returns>
    /// <exception cref="DiagnosticException">Tampered, expired or cross-scope cursor.</exception>
    CursorState Decode(string token, CursorScope expected);
}

/// <summary>Scope a cursor is bound to.</summary>
/// <param name="Kind">builds, tests or log.</param>
/// <param name="ConfigurationId">Canonical configuration ID.</param>
/// <param name="BuildId">Build ID, or 0.</param>
/// <param name="BranchKey">Branch selection key.</param>
/// <param name="Filter">Filter fingerprint.</param>
/// <param name="Sort">Sort fingerprint.</param>
/// <param name="PageSize">Page size.</param>
public sealed record CursorScope(string Kind, string ConfigurationId, long BuildId, string BranchKey, string Filter, string Sort, int PageSize);

/// <summary>Decoded cursor state.</summary>
/// <param name="UpperBound">Upper build-ID boundary.</param>
/// <param name="Offset">Continuation offset.</param>
public sealed record CursorState(long UpperBound, int Offset);

/// <summary>Single authorization service for every tool operation (SEC-001).</summary>
public interface IBuildAuthorizationService
{
    /// <summary>All allowlisted configurations.</summary>
    /// <returns>The configurations.</returns>
    IReadOnlyList<AllowedConfiguration> ListConfigurations();

    /// <summary>Resolves an alias from the immutable allowlist.</summary>
    /// <param name="alias">Alias.</param>
    /// <returns>The configuration.</returns>
    /// <exception cref="DiagnosticException">Invalid input or neutral NOT_FOUND.</exception>
    AllowedConfiguration ResolveAlias(string? alias);

    /// <summary>Authorizes a build ID through a minimal ownership lookup before any detail request.</summary>
    /// <param name="buildId">Build ID.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The authorized build.</returns>
    /// <exception cref="DiagnosticException">Neutral NOT_FOUND for missing, unauthorized or foreign builds.</exception>
    Task<AuthorizedBuild> AuthorizeBuildAsync(long buildId, CancellationToken cancellationToken);

    /// <summary>Revalidates that a response belongs to the authorized configuration (SEC-049).</summary>
    /// <param name="configuration">Authorized configuration.</param>
    /// <param name="responseBuildTypeId">BuildType ID found in the response.</param>
    /// <exception cref="DiagnosticException">Neutral NOT_FOUND on mismatch.</exception>
    void EnsureOwned(AllowedConfiguration configuration, string? responseBuildTypeId);
}

/// <summary>Typed, read-only TeamCity gateway. No raw locators or HTTP types cross this boundary.</summary>
public interface ITeamCityGateway
{
    /// <summary>Reads the TeamCity version (mandatory endpoint).</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Version string.</returns>
    Task<string> GetServerVersionAsync(CancellationToken cancellationToken);

    /// <summary>Verifies a buildType ID through a narrow REST call.</summary>
    /// <param name="buildTypeId">Candidate ID.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The resolved buildType.</returns>
    Task<ResolvedBuildType> GetBuildTypeAsync(string buildTypeId, CancellationToken cancellationToken);

    /// <summary>Probes an optional capability for a configuration.</summary>
    /// <param name="capability">Capability.</param>
    /// <param name="buildTypeId">Canonical configuration ID.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True if supported.</returns>
    Task<bool> ProbeCapabilityAsync(OptionalCapability capability, string buildTypeId, CancellationToken cancellationToken);

    /// <summary>Minimal ownership lookup; null when missing or not visible.</summary>
    /// <param name="buildId">Build ID.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Ownership or null.</returns>
    Task<BuildOwnership?> GetBuildOwnershipAsync(long buildId, CancellationToken cancellationToken);

    /// <summary>Lists builds of one configuration with explicit locator filtering.</summary>
    /// <param name="query">Query.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Builds in TeamCity order.</returns>
    Task<IReadOnlyList<BuildSummary>> ListBuildsAsync(BuildListQuery query, CancellationToken cancellationToken);

    /// <summary>Reads one build; null when not visible.</summary>
    /// <param name="buildId">Authorized build ID.</param>
    /// <param name="includeProperties">Whether to include resolved properties.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Details or null.</returns>
    Task<BuildDetails?> GetBuildDetailsAsync(long buildId, bool includeProperties, CancellationToken cancellationToken);

    /// <summary>Reads structured build problems of an authorized build.</summary>
    /// <param name="buildId">Authorized build ID.</param>
    /// <param name="count">Maximum number of problems.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Problems.</returns>
    Task<IReadOnlyList<BuildProblem>> GetBuildProblemsAsync(long buildId, int count, CancellationToken cancellationToken);

    /// <summary>Reads failed test occurrences of an authorized build.</summary>
    /// <param name="buildId">Authorized build ID.</param>
    /// <param name="start">Offset.</param>
    /// <param name="count">Maximum number of tests.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Failed tests.</returns>
    Task<IReadOnlyList<TestOccurrence>> GetFailedTestsAsync(long buildId, int start, int count, CancellationToken cancellationToken);

    /// <summary>Streams a bounded log excerpt.</summary>
    /// <param name="buildId">Authorized build ID.</param>
    /// <param name="request">Request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Excerpt.</returns>
    Task<LogResult> ReadBuildLogAsync(long buildId, LogRequest request, CancellationToken cancellationToken);

    /// <summary>Reads effective settings of an allowlisted configuration.</summary>
    /// <param name="buildTypeId">Canonical ID.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Raw settings.</returns>
    Task<RawBuildTypeSettings> GetBuildTypeSettingsAsync(string buildTypeId, CancellationToken cancellationToken);

    /// <summary>Reads names of agents compatible with an allowlisted configuration.</summary>
    /// <param name="buildTypeId">Canonical ID.</param>
    /// <param name="count">Maximum number of agents.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Agent names.</returns>
    Task<IReadOnlyList<string>> GetCompatibleAgentNamesAsync(string buildTypeId, int count, CancellationToken cancellationToken);
}

/// <summary>Diagnostic evidence services (spec section 9).</summary>
public interface IBuildDiagnosticsService
{
    /// <summary>Ordered failure observations of a build.</summary>
    /// <param name="buildId">Build ID.</param>
    /// <param name="maxItems">Optional maximum number of observations.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Result.</returns>
    Task<ToolResult> GetFailuresAsync(long buildId, int? maxItems, CancellationToken cancellationToken);

    /// <summary>Bounded failed tests of a build.</summary>
    /// <param name="buildId">Build ID.</param>
    /// <param name="cursor">Continuation cursor.</param>
    /// <param name="pageSize">Page size.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Result.</returns>
    Task<ToolResult> GetFailedTestsAsync(long buildId, string? cursor, int? pageSize, CancellationToken cancellationToken);

    /// <summary>Bounded log excerpt of a build.</summary>
    /// <param name="buildId">Build ID.</param>
    /// <param name="filter">Literal case-insensitive substring filter.</param>
    /// <param name="stepId">1-based step index.</param>
    /// <param name="cursor">Continuation cursor.</param>
    /// <param name="maxLines">Maximum lines.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Result.</returns>
    Task<ToolResult> GetLogAsync(long buildId, string? filter, string? stepId, string? cursor, int? maxLines, CancellationToken cancellationToken);
}
