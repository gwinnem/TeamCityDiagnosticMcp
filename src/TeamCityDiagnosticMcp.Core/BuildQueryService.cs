namespace TeamCityDiagnosticMcp.Core;

/// <summary>Caller-facing build representation. State and status are separate; flags are never merged.</summary>
/// <param name="Id">Build ID.</param>
/// <param name="Number">Build number.</param>
/// <param name="ConfigurationAlias">Alias of the owning configuration.</param>
/// <param name="ConfigurationId">Canonical configuration ID.</param>
/// <param name="State">queued, running or finished.</param>
/// <param name="Status">SUCCESS, FAILURE, ERROR or UNKNOWN.</param>
/// <param name="StatusText">Untrusted status text (sanitized on output).</param>
/// <param name="BranchName">Branch name.</param>
/// <param name="IsDefaultBranch">Default-branch flag.</param>
/// <param name="Personal">Personal build flag.</param>
/// <param name="Composite">Composite build flag.</param>
/// <param name="Canceled">Canceled flag.</param>
/// <param name="FailedToStart">Failed-to-start flag.</param>
/// <param name="QueuedAt">Queue time.</param>
/// <param name="StartedAt">Start time.</param>
/// <param name="FinishedAt">Finish time.</param>
/// <param name="Url">Validated TeamCity UI URL.</param>
public sealed record BuildView(
    long Id,
    string? Number,
    string ConfigurationAlias,
    string ConfigurationId,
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
    DateTimeOffset? FinishedAt,
    string Url);

/// <summary>Build status, history, latest and previous-success queries (R-001, R-004).</summary>
public sealed class BuildQueryService
{
    private const int MaxScanBuilds = 1000;
    private const int MaxScanOffset = 5000;
    private const int LatestWindow = 10;
    private const string OrderingNote = "Builds are ordered newest first by queue timestamp, then by numeric build ID; builds without any timestamp sort last. Personal builds are excluded.";
    private const string ContinuityNote = "Pagination is best-effort: TeamCity retention or deletion may affect continuity and snapshot isolation is not provided.";

    private readonly IBuildAuthorizationService _authorization;
    private readonly ITeamCityGateway _gateway;
    private readonly ICursorCodec _cursors;
    private readonly TeamCityUrlPolicy _urls;
    private readonly LimitsOptions _limits;

    /// <summary>Creates the service.</summary>
    /// <param name="authorization">Authorization service.</param>
    /// <param name="gateway">Gateway.</param>
    /// <param name="cursors">Cursor codec.</param>
    /// <param name="urls">URL policy.</param>
    /// <param name="limits">Limits.</param>
    public BuildQueryService(IBuildAuthorizationService authorization, ITeamCityGateway gateway, ICursorCodec cursors, TeamCityUrlPolicy urls, LimitsOptions limits)
    {
        _authorization = authorization;
        _gateway = gateway;
        _cursors = cursors;
        _urls = urls;
        _limits = limits;
    }

    /// <summary>Lists configured aliases and canonical IDs (AC-FUNC-001).</summary>
    /// <returns>Result.</returns>
    public ToolResult ListConfigurations()
    {
        var items = _authorization.ListConfigurations()
            .Select(c => new { alias = c.Alias, canonicalId = c.CanonicalId, url = _urls.EnsureUiUrl(c.Url) })
            .ToList();
        return new ToolResult(new { configurations = items }, new SourceInfo(_urls.ServerAlias), CompletenessFactory.Complete(), Array.Empty<string>());
    }

    /// <summary>Lists a bounded, scoped, ordered page of builds (AC-FUNC-002).</summary>
    /// <param name="alias">Configuration alias.</param>
    /// <param name="pageSize">Page size.</param>
    /// <param name="cursor">Continuation cursor.</param>
    /// <param name="branch">Explicit branch.</param>
    /// <param name="allBranches">All-branches opt-in.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Result.</returns>
    public async Task<ToolResult> ListBuildsAsync(string? alias, int? pageSize, string? cursor, string? branch, bool? allBranches, CancellationToken cancellationToken)
    {
        var config = _authorization.ResolveAlias(alias);
        var size = InputValidator.PageSize(pageSize, _limits.PageSize);
        var selector = InputValidator.ResolveBranch(branch, allBranches);
        var scope = new CursorScope("builds", config.CanonicalId, 0, selector.Key, "state:any", "queue-desc", size);
        var state = cursor is null ? null : _cursors.Decode(cursor, scope);
        var upper = state?.UpperBound ?? long.MaxValue;
        var offset = state?.Offset ?? 0;
        if (offset > MaxScanOffset)
        {
            throw new DiagnosticException(ErrorCode.LimitExceeded, "The pagination offset exceeds the supported maximum.");
        }

        var (eligible, scanLimited) = await CollectAsync(config, selector, "any", null, upper, offset + size + 1, cancellationToken).ConfigureAwait(false);
        var ordered = BuildOrdering.NewestFirst(eligible);
        var page = ordered.Skip(offset).Take(size).ToList();
        var hasMore = ordered.Count > offset + size;
        var newUpper = state?.UpperBound ?? (eligible.Count > 0 ? eligible.Max(b => b.Id) : long.MaxValue);
        var next = hasMore ? _cursors.Encode(scope, newUpper, offset + size) : null;

        var warnings = new List<string> { OrderingNote, ContinuityNote };
        if (scanLimited)
        {
            warnings.Add("The internal scan limit was reached; results may be incomplete.");
        }

        var completeness = CompletenessFactory.Create(scanLimited ? CompletenessState.Partial : CompletenessState.Complete, hasMore || scanLimited, next);
        var data = new { builds = page.Select(b => ToView(config, b)).ToList(), count = page.Count, pageSize = size };
        return new ToolResult(data, new SourceInfo(_urls.ServerAlias, config.CanonicalId, null, _urls.EnsureUiUrl(config.Url)), completeness, warnings);
    }

    /// <summary>Returns the newest matching build (AC-FUNC-003, AC-FUNC-004).</summary>
    /// <param name="alias">Configuration alias.</param>
    /// <param name="mode">any or completed.</param>
    /// <param name="branch">Explicit branch.</param>
    /// <param name="allBranches">All-branches opt-in.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Result.</returns>
    public async Task<ToolResult> GetLatestAsync(string? alias, string? mode, string? branch, bool? allBranches, CancellationToken cancellationToken)
    {
        var config = _authorization.ResolveAlias(alias);
        var normalizedMode = InputValidator.Mode(mode);
        var selector = InputValidator.ResolveBranch(branch, allBranches);
        var state = normalizedMode == "completed" ? "finished" : "any";
        var builds = await _gateway.ListBuildsAsync(new BuildListQuery(config.CanonicalId, selector, state, null, 0, LatestWindow), cancellationToken).ConfigureAwait(false);
        foreach (var build in builds)
        {
            _authorization.EnsureOwned(config, build.BuildTypeId);
        }

        var latest = BuildOrdering.NewestFirst(builds).FirstOrDefault();
        if (latest is null)
        {
            throw new DiagnosticException(ErrorCode.NotFound, "No build matches this configuration and branch selection.");
        }

        return BuildResult(config, latest, new List<string> { OrderingNote });
    }

    /// <summary>Returns authorized build details (AC-FUNC-005).</summary>
    /// <param name="buildId">Build ID.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Result.</returns>
    public async Task<ToolResult> GetBuildAsync(long buildId, CancellationToken cancellationToken)
    {
        var authorized = await _authorization.AuthorizeBuildAsync(buildId, cancellationToken).ConfigureAwait(false);
        var details = await _gateway.GetBuildDetailsAsync(buildId, false, cancellationToken).ConfigureAwait(false)
            ?? throw DiagnosticException.NotFound();
        if (details.Summary.Id != buildId)
        {
            throw DiagnosticException.NotFound();
        }

        _authorization.EnsureOwned(authorized.Config, details.Summary.BuildTypeId);
        var warnings = new List<string>();
        if (!string.Equals(details.Summary.State, "finished", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add("The build has not finished; its fields may still change.");
        }

        var data = new
        {
            build = ToView(authorized.Config, details.Summary),
            agentName = details.AgentName,
            revisions = details.Revisions
        };
        return new ToolResult(
            data,
            new SourceInfo(_urls.ServerAlias, authorized.Config.CanonicalId, buildId, _urls.BuildUrl(authorized.Config.CanonicalId, buildId)),
            CompletenessFactory.Complete(),
            warnings);
    }

    /// <summary>
    /// Finds the most recent earlier successful build on the same configuration. For a given
    /// <paramref name="beforeBuildId"/> the default branch is that build's own branch (AC-COMP-002).
    /// </summary>
    /// <param name="alias">Configuration alias.</param>
    /// <param name="beforeBuildId">Reference build; only strictly earlier builds qualify.</param>
    /// <param name="branch">Explicit branch overriding the default.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Result; NOT_FOUND when no prior success exists (AC-COMP-003).</returns>
    public async Task<ToolResult> GetLastSuccessfulAsync(string? alias, long? beforeBuildId, string? branch, CancellationToken cancellationToken)
    {
        var config = _authorization.ResolveAlias(alias);
        var explicitBranch = InputValidator.OptionalBranch(branch);
        var selector = explicitBranch is null ? BranchSelector.DefaultBranch : BranchSelector.Named(explicitBranch);
        long? before = null;
        if (beforeBuildId is not null)
        {
            before = InputValidator.RequireId(beforeBuildId.Value, "beforeBuildId");
            var reference = await _authorization.AuthorizeBuildAsync(before.Value, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(reference.Config.CanonicalId, config.CanonicalId, StringComparison.OrdinalIgnoreCase))
            {
                throw DiagnosticException.NotFound();
            }

            if (explicitBranch is null && reference.Ownership.BranchName is { Length: > 0 } ownBranch)
            {
                selector = BranchSelector.Named(ownBranch);
            }
        }

        var (candidates, scanLimited) = await CollectAsync(config, selector, "finished", "SUCCESS", before ?? long.MaxValue, MaxScanBuilds, cancellationToken, strictlyBelow: before is not null, stopAfterFirstMatch: true).ConfigureAwait(false);
        var match = BuildOrdering.NewestFirst(candidates.Where(b => !b.Canceled && !b.FailedToStart)).FirstOrDefault();
        if (match is null)
        {
            throw new DiagnosticException(
                ErrorCode.NotFound,
                scanLimited
                    ? "No earlier successful build was found within the scanned history window."
                    : "No earlier successful build exists for this configuration and branch.");
        }

        return BuildResult(config, match, new List<string> { OrderingNote });
    }

    private ToolResult BuildResult(AllowedConfiguration config, BuildSummary build, List<string> warnings)
    {
        var url = _urls.BuildUrl(config.CanonicalId, build.Id);
        return new ToolResult(
            new { build = ToView(config, build) },
            new SourceInfo(_urls.ServerAlias, config.CanonicalId, build.Id, url),
            CompletenessFactory.Complete(),
            warnings);
    }

    private BuildView ToView(AllowedConfiguration config, BuildSummary b) => new(
        b.Id, b.Number, config.Alias, config.CanonicalId, b.State, b.Status, b.StatusText, b.BranchName, b.IsDefaultBranch,
        b.Personal, b.Composite, b.Canceled, b.FailedToStart, b.QueuedAt, b.StartedAt, b.FinishedAt,
        _urls.BuildUrl(config.CanonicalId, b.Id));

    private async Task<(List<BuildSummary> Eligible, bool ScanLimited)> CollectAsync(
        AllowedConfiguration config,
        BranchSelector selector,
        string state,
        string? status,
        long upper,
        int needed,
        CancellationToken cancellationToken,
        bool strictlyBelow = false,
        bool stopAfterFirstMatch = false)
    {
        var eligible = new List<BuildSummary>();
        var scanned = 0;
        var start = 0;
        while (eligible.Count < needed && scanned < MaxScanBuilds)
        {
            var count = Math.Min(LimitsOptions.PageSizeHardMax, Math.Max(1, needed - eligible.Count));
            if (stopAfterFirstMatch)
            {
                count = LimitsOptions.PageSizeHardMax;
            }

            var page = await _gateway.ListBuildsAsync(new BuildListQuery(config.CanonicalId, selector, state, status, start, count), cancellationToken).ConfigureAwait(false);
            foreach (var build in page)
            {
                scanned++;
                _authorization.EnsureOwned(config, build.BuildTypeId);
                var within = strictlyBelow ? build.Id < upper : build.Id <= upper;
                if (within)
                {
                    eligible.Add(build);
                }
            }

            if (page.Count < count)
            {
                return (eligible, false);
            }

            if (stopAfterFirstMatch && eligible.Count > 0)
            {
                return (eligible, false);
            }

            start += page.Count;
        }

        return (eligible, eligible.Count < needed);
    }
}
