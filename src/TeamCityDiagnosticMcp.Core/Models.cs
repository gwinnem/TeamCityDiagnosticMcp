namespace TeamCityDiagnosticMcp.Core;

/// <summary>How the branch filter is applied (spec section 7).</summary>
public enum BranchMode
{
    /// <summary>TeamCity default branch.</summary>
    Default,

    /// <summary>One explicit branch.</summary>
    Named,

    /// <summary>All branches of the same configuration (explicit opt-in).</summary>
    All
}

/// <summary>Branch selection applied consistently to list, latest, history and previous-success.</summary>
/// <param name="Mode">Selection mode.</param>
/// <param name="Name">Branch name when <see cref="BranchMode.Named"/>.</param>
public sealed record BranchSelector(BranchMode Mode, string? Name)
{
    /// <summary>The TeamCity default branch.</summary>
    public static BranchSelector DefaultBranch { get; } = new(BranchMode.Default, null);

    /// <summary>All branches.</summary>
    public static BranchSelector AllBranches { get; } = new(BranchMode.All, null);

    /// <summary>Creates an explicit branch selector.</summary>
    /// <param name="name">Validated branch name.</param>
    /// <returns>The selector.</returns>
    public static BranchSelector Named(string name) => new(BranchMode.Named, name);

    /// <summary>Stable key used in cursor scope binding.</summary>
    public string Key => Mode switch
    {
        BranchMode.Named => "n:" + Name,
        BranchMode.All => "all",
        _ => "default"
    };
}

/// <summary>Minimal ownership information of a build used for authorization (SEC-002).</summary>
/// <param name="Id">Build ID.</param>
/// <param name="BuildTypeId">Canonical buildType ID that owns the build.</param>
/// <param name="BranchName">Branch name if reported.</param>
public sealed record BuildOwnership(long Id, string BuildTypeId, string? BranchName);

/// <summary>Build summary. State and status are kept distinct and are never conflated.</summary>
/// <param name="Id">Build ID.</param>
/// <param name="Number">Build number.</param>
/// <param name="BuildTypeId">Owning buildType ID.</param>
/// <param name="State">queued, running or finished.</param>
/// <param name="Status">SUCCESS, FAILURE, ERROR or UNKNOWN.</param>
/// <param name="StatusText">Status text from TeamCity (untrusted).</param>
/// <param name="BranchName">Branch name.</param>
/// <param name="IsDefaultBranch">Whether the build ran on the default branch.</param>
/// <param name="Personal">Personal build flag.</param>
/// <param name="Composite">Composite build flag, if reported.</param>
/// <param name="Canceled">Whether the build was canceled.</param>
/// <param name="FailedToStart">Whether the build failed to start.</param>
/// <param name="QueuedAt">Queue timestamp.</param>
/// <param name="StartedAt">Start timestamp.</param>
/// <param name="FinishedAt">Finish timestamp.</param>
public sealed record BuildSummary(
    long Id,
    string? Number,
    string BuildTypeId,
    string State,
    string Status,
    string? StatusText,
    string? BranchName,
    bool? IsDefaultBranch,
    bool Personal,
    bool? Composite,
    bool Canceled,
    bool FailedToStart,
    DateTimeOffset? QueuedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt);

/// <summary>Commit revision information of a build.</summary>
/// <param name="Version">Revision identifier.</param>
/// <param name="VcsBranchName">VCS branch name.</param>
public sealed record RevisionInfo(string Version, string? VcsBranchName);

/// <summary>A name/value property with secret flag.</summary>
/// <param name="Name">Property name.</param>
/// <param name="Value">Value; null when masked.</param>
/// <param name="IsSecret">Whether the value is a secret and was withheld.</param>
public sealed record NameValue(string Name, string? Value, bool IsSecret);

/// <summary>Detailed build information.</summary>
/// <param name="Summary">Summary fields.</param>
/// <param name="AgentName">Agent name if reported.</param>
/// <param name="Revisions">VCS revisions.</param>
/// <param name="Properties">Resolved build properties (only when requested).</param>
/// <param name="PropertiesAvailable">Whether properties were available.</param>
public sealed record BuildDetails(BuildSummary Summary, string? AgentName, IReadOnlyList<RevisionInfo> Revisions, IReadOnlyList<NameValue> Properties, bool PropertiesAvailable);

/// <summary>Query for a bounded page of builds, always scoped to one buildType.</summary>
/// <param name="BuildTypeId">Canonical buildType ID.</param>
/// <param name="Branch">Branch selection.</param>
/// <param name="State">Locator state: <c>any</c> or <c>finished</c>.</param>
/// <param name="Status">Optional status filter, for example SUCCESS.</param>
/// <param name="Start">Zero-based offset in TeamCity order.</param>
/// <param name="Count">Maximum number of builds (1-100).</param>
public sealed record BuildListQuery(string BuildTypeId, BranchSelector Branch, string State, string? Status, int Start, int Count);

/// <summary>A structured build problem (untrusted text).</summary>
/// <param name="Type">TeamCity problem type.</param>
/// <param name="Identity">Problem identity.</param>
/// <param name="Details">Problem details text.</param>
public sealed record BuildProblem(string Type, string? Identity, string? Details);

/// <summary>A failed test occurrence (untrusted text).</summary>
/// <param name="Name">Test name.</param>
/// <param name="Status">Test status.</param>
/// <param name="Details">Combined message and stack trace.</param>
/// <param name="DurationMs">Duration in milliseconds.</param>
/// <param name="Muted">Whether muted.</param>
/// <param name="Ignored">Whether ignored.</param>
public sealed record TestOccurrence(string Name, string Status, string? Details, long? DurationMs, bool? Muted, bool? Ignored);

/// <summary>Result of reading a bounded log excerpt.</summary>
/// <param name="Lines">Selected lines.</param>
/// <param name="NextLine">Absolute line number at which a continuation should start.</param>
/// <param name="MoreAvailable">Whether more log content exists beyond what was scanned.</param>
/// <param name="ScanBudgetExhausted">Whether the upstream byte budget stopped the scan.</param>
public sealed record LogResult(IReadOnlyList<LogLine> Lines, int NextLine, bool MoreAvailable, bool ScanBudgetExhausted);

/// <summary>One log line (untrusted text) with step context.</summary>
/// <param name="Number">Absolute 1-based line number.</param>
/// <param name="Text">Line text, bounded to the per-line limit.</param>
/// <param name="Truncated">Whether the line was shortened.</param>
/// <param name="StepIndex">1-based step index from the nearest <c>[Step n/m]</c> marker.</param>
/// <param name="StepName">Step name when a step header was seen.</param>
public sealed record LogLine(int Number, string Text, bool Truncated, int? StepIndex, string? StepName);

/// <summary>Request for a log excerpt.</summary>
/// <param name="StartLine">First absolute line number to consider (1-based).</param>
/// <param name="MaxLines">Maximum selected lines to return.</param>
/// <param name="Selector">Line selector that observes every scanned line.</param>
/// <param name="MaxScanBytes">Upstream byte budget.</param>
public sealed record LogRequest(int StartLine, int MaxLines, ILogLineSelector Selector, long MaxScanBytes);

/// <summary>Decides which scanned log lines are returned. It observes every line to track context.</summary>
public interface ILogLineSelector
{
    /// <summary>Current step index derived from markers seen so far.</summary>
    int? CurrentStepIndex { get; }

    /// <summary>Current step name derived from headers seen so far.</summary>
    string? CurrentStepName { get; }

    /// <summary>Observes a line and decides whether it is selected.</summary>
    /// <param name="line">Raw line text.</param>
    /// <returns>True to include the line.</returns>
    bool Accept(string line);
}

/// <summary>Raw dependency entry from build configuration settings.</summary>
/// <param name="Kind">snapshot or artifact.</param>
/// <param name="Disabled">Whether disabled.</param>
/// <param name="SourceBuildTypeId">Source configuration ID (may be foreign; never returned unless allowlisted).</param>
public sealed record RawDependency(string Kind, bool Disabled, string? SourceBuildTypeId);

/// <summary>Raw step, trigger or requirement entry.</summary>
/// <param name="Id">Entry ID.</param>
/// <param name="Name">Entry name when present.</param>
/// <param name="Type">Runner or trigger type.</param>
/// <param name="Disabled">Whether disabled.</param>
/// <param name="Properties">Entry properties (values not yet sanitized).</param>
public sealed record RawSettingsEntry(string? Id, string? Name, string? Type, bool Disabled, IReadOnlyList<NameValue> Properties);

/// <summary>Raw VCS entry; only generic metadata is kept (SEC-048).</summary>
/// <param name="VcsType">VCS type name (for example jetbrains.git).</param>
/// <param name="CheckoutRules">Checkout rules text.</param>
public sealed record RawVcsEntry(string? VcsType, string? CheckoutRules);

/// <summary>Raw buildType settings returned by the gateway.</summary>
/// <param name="Id">Canonical ID echoed by TeamCity (revalidated by callers).</param>
/// <param name="Paused">Whether paused.</param>
/// <param name="Steps">Build steps.</param>
/// <param name="Triggers">Triggers.</param>
/// <param name="Parameters">Parameters.</param>
/// <param name="Dependencies">Dependencies.</param>
/// <param name="VcsEntries">VCS entries.</param>
/// <param name="AgentRequirements">Agent requirements.</param>
/// <param name="CompatibleAgents">Compatible agent names; null when unavailable.</param>
/// <param name="UnavailableFields">Fields the server did not provide.</param>
public sealed record RawBuildTypeSettings(
    string Id,
    bool? Paused,
    IReadOnlyList<RawSettingsEntry> Steps,
    IReadOnlyList<RawSettingsEntry> Triggers,
    IReadOnlyList<NameValue> Parameters,
    IReadOnlyList<RawDependency> Dependencies,
    IReadOnlyList<RawVcsEntry> VcsEntries,
    IReadOnlyList<RawSettingsEntry> AgentRequirements,
    IReadOnlyList<string>? CompatibleAgents,
    IReadOnlyList<string> UnavailableFields);

/// <summary>Result of verifying a buildType through the REST API.</summary>
/// <param name="Id">Canonical ID.</param>
/// <param name="Name">Display name (never returned to callers).</param>
public sealed record ResolvedBuildType(string Id, string Name);

/// <summary>Optional TeamCity capabilities probed at startup.</summary>
public enum OptionalCapability
{
    /// <summary>The testOccurrences endpoint.</summary>
    TestOccurrences,

    /// <summary>The problemOccurrences endpoint.</summary>
    ProblemOccurrences,

    /// <summary>Compatible agent queries.</summary>
    Agents
}

/// <summary>An authorized build with the configuration that owns it.</summary>
/// <param name="Config">Owning allowlisted configuration.</param>
/// <param name="Ownership">Minimal ownership information.</param>
public sealed record AuthorizedBuild(AllowedConfiguration Config, BuildOwnership Ownership);

/// <summary>Deterministic ordering of builds: queue timestamp, then numeric build ID (spec section 7).</summary>
public static class BuildOrdering
{
    /// <summary>
    /// Ordering key. The queue timestamp exists for queued, running and finished builds alike, so
    /// queued builds sort naturally; builds with no timestamp at all sort last and fall back to the ID.
    /// </summary>
    /// <param name="build">Build.</param>
    /// <returns>The sort key.</returns>
    public static (DateTimeOffset Timestamp, long Id) Key(BuildSummary build)
        => (build.QueuedAt ?? build.StartedAt ?? build.FinishedAt ?? DateTimeOffset.MinValue, build.Id);

    /// <summary>Sorts newest first.</summary>
    /// <param name="builds">Builds.</param>
    /// <returns>Ordered list.</returns>
    public static List<BuildSummary> NewestFirst(IEnumerable<BuildSummary> builds)
        => builds.OrderByDescending(b => Key(b).Timestamp).ThenByDescending(b => b.Id).ToList();
}
