using TeamCityDiagnosticMcp.Core;

namespace TeamCityDiagnosticMcp.Diagnostics;

/// <summary>One observed difference between two builds.</summary>
/// <param name="Field">Compared field.</param>
/// <param name="Left">Value in the left (baseline) build.</param>
/// <param name="Right">Value in the right (candidate) build.</param>
public sealed record Difference(string Field, string? Left, string? Right);

/// <summary>Evidence-backed comparison of two independently authorized builds (R-004, AC-COMP-001).</summary>
public sealed class BuildComparisonService
{
    private const int MaxListItems = 100;
    private const int TestWindow = MaxListItems + 1;

    private readonly IBuildAuthorizationService _authorization;
    private readonly ITeamCityGateway _gateway;
    private readonly ICapabilityAccessor _capabilities;
    private readonly TeamCityUrlPolicy _urls;

    /// <summary>Creates the service.</summary>
    /// <param name="authorization">Authorization service.</param>
    /// <param name="gateway">Gateway.</param>
    /// <param name="capabilities">Capability accessor.</param>
    /// <param name="urls">URL policy.</param>
    public BuildComparisonService(IBuildAuthorizationService authorization, ITeamCityGateway gateway, ICapabilityAccessor capabilities, TeamCityUrlPolicy urls)
    {
        _authorization = authorization;
        _gateway = gateway;
        _capabilities = capabilities;
        _urls = urls;
    }

    /// <summary>Compares two builds; only fields available from both are compared and masked secrets are never compared.</summary>
    /// <param name="leftBuildId">Baseline build.</param>
    /// <param name="rightBuildId">Candidate build.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Result.</returns>
    public async Task<ToolResult> CompareAsync(long leftBuildId, long rightBuildId, CancellationToken cancellationToken)
    {
        var left = await _authorization.AuthorizeBuildAsync(leftBuildId, cancellationToken).ConfigureAwait(false);
        var right = await _authorization.AuthorizeBuildAsync(rightBuildId, cancellationToken).ConfigureAwait(false);

        var leftDetails = await LoadAsync(left, leftBuildId, cancellationToken).ConfigureAwait(false);
        var rightDetails = await LoadAsync(right, rightBuildId, cancellationToken).ConfigureAwait(false);

        var unavailable = new List<string>();
        var warnings = new List<string>();
        var truncated = false;
        var differences = new List<Difference>();

        Compare(differences, "configurationId", left.Config.CanonicalId, right.Config.CanonicalId);
        var l = leftDetails.Summary;
        var r = rightDetails.Summary;
        Compare(differences, "state", l.State, r.State);
        Compare(differences, "status", l.Status, r.Status);
        Compare(differences, "statusText", l.StatusText, r.StatusText);
        Compare(differences, "branchName", l.BranchName, r.BranchName);
        Compare(differences, "canceled", l.Canceled.ToString(), r.Canceled.ToString());
        Compare(differences, "failedToStart", l.FailedToStart.ToString(), r.FailedToStart.ToString());
        if (leftDetails.AgentName is not null && rightDetails.AgentName is not null)
        {
            Compare(differences, "agentName", leftDetails.AgentName, rightDetails.AgentName);
        }
        else
        {
            unavailable.Add("agentName");
        }

        var leftDuration = Duration(l);
        var rightDuration = Duration(r);
        if (leftDuration is not null && rightDuration is not null)
        {
            Compare(differences, "durationSeconds", ((long)leftDuration.Value.TotalSeconds).ToString(), ((long)rightDuration.Value.TotalSeconds).ToString());
        }
        else
        {
            unavailable.Add("durationSeconds");
        }

        if (leftDetails.Revisions.Count > 0 && rightDetails.Revisions.Count > 0)
        {
            Compare(differences, "revisions", Join(leftDetails.Revisions.Select(x => x.Version)), Join(rightDetails.Revisions.Select(x => x.Version)));
        }
        else
        {
            unavailable.Add("revisions");
        }

        object? parameters = null;
        if (leftDetails.PropertiesAvailable && rightDetails.PropertiesAvailable)
        {
            var (changed, added, removed, excluded, cut) = CompareParameters(leftDetails.Properties, rightDetails.Properties);
            truncated |= cut;
            parameters = new { changed, addedInRight = added, removedFromRight = removed, secretOrMaskedExcluded = excluded };
        }
        else
        {
            unavailable.Add("parameters");
        }

        object? tests = null;
        if (_capabilities.Current.TestOccurrences)
        {
            var leftTests = await _gateway.GetFailedTestsAsync(leftBuildId, 0, TestWindow, cancellationToken).ConfigureAwait(false);
            var rightTests = await _gateway.GetFailedTestsAsync(rightBuildId, 0, TestWindow, cancellationToken).ConfigureAwait(false);
            var cutTests = leftTests.Count > MaxListItems || rightTests.Count > MaxListItems;
            truncated |= cutTests;
            var leftNames = leftTests.Take(MaxListItems).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
            var rightNames = rightTests.Take(MaxListItems).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
            tests = new
            {
                newlyFailingInRight = rightNames.Except(leftNames).OrderBy(n => n, StringComparer.Ordinal).ToList(),
                failingOnlyInLeft = leftNames.Except(rightNames).OrderBy(n => n, StringComparer.Ordinal).ToList(),
                failingInBoth = leftNames.Intersect(rightNames).Count(),
                truncated = cutTests
            };
            if (cutTests)
            {
                warnings.Add($"Failed tests were compared over the first {MaxListItems} entries per build only.");
            }
        }
        else
        {
            unavailable.Add("failedTests");
        }

        if (l.Id == r.Id)
        {
            warnings.Add("Both identifiers refer to the same build.");
        }

        var data = new
        {
            left = Brief(left, l),
            right = Brief(right, r),
            sameConfiguration = string.Equals(left.Config.CanonicalId, right.Config.CanonicalId, StringComparison.OrdinalIgnoreCase),
            differences,
            parameters,
            failedTests = tests,
            note = "Only fields available from both builds are compared; secret values are never compared or revealed."
        };

        var state = unavailable.Count > 0 || truncated ? CompletenessState.Partial : CompletenessState.Complete;
        return new ToolResult(
            data,
            new SourceInfo(_urls.ServerAlias, right.Config.CanonicalId, rightBuildId, _urls.BuildUrl(right.Config.CanonicalId, rightBuildId)),
            CompletenessFactory.Create(state, truncated, null, unavailable),
            warnings);
    }

    private object Brief(AuthorizedBuild build, BuildSummary summary) => new
    {
        id = summary.Id,
        number = summary.Number,
        configurationAlias = build.Config.Alias,
        configurationId = build.Config.CanonicalId,
        url = _urls.BuildUrl(build.Config.CanonicalId, summary.Id)
    };

    private async Task<BuildDetails> LoadAsync(AuthorizedBuild authorized, long buildId, CancellationToken cancellationToken)
    {
        var details = await _gateway.GetBuildDetailsAsync(buildId, true, cancellationToken).ConfigureAwait(false)
            ?? throw DiagnosticException.NotFound();
        if (details.Summary.Id != buildId)
        {
            throw DiagnosticException.NotFound();
        }

        _authorization.EnsureOwned(authorized.Config, details.Summary.BuildTypeId);
        return details;
    }

    private static void Compare(List<Difference> differences, string field, string? left, string? right)
    {
        if (!string.Equals(left, right, StringComparison.Ordinal))
        {
            differences.Add(new Difference(field, left, right));
        }
    }

    private static string Join(IEnumerable<string> values) => string.Join(",", values.OrderBy(v => v, StringComparer.Ordinal));

    private static TimeSpan? Duration(BuildSummary summary)
        => summary.StartedAt is { } start && summary.FinishedAt is { } finish && finish >= start ? finish - start : null;

    private static (List<Difference> Changed, List<string> Added, List<string> Removed, int Excluded, bool Truncated) CompareParameters(
        IReadOnlyList<NameValue> left,
        IReadOnlyList<NameValue> right)
    {
        var excluded = left.Count(p => p.IsSecret) + right.Count(p => p.IsSecret);
        var leftMap = left.Where(p => !p.IsSecret).GroupBy(p => p.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
        var rightMap = right.Where(p => !p.IsSecret).GroupBy(p => p.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);

        var changed = leftMap.Where(kv => rightMap.TryGetValue(kv.Key, out var value) && !string.Equals(kv.Value, value, StringComparison.Ordinal))
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new Difference(kv.Key, kv.Value, rightMap[kv.Key]))
            .ToList();
        var added = rightMap.Keys.Except(leftMap.Keys).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var removed = leftMap.Keys.Except(rightMap.Keys).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var cut = changed.Count > MaxListItems || added.Count > MaxListItems || removed.Count > MaxListItems;
        return (changed.Take(MaxListItems).ToList(), added.Take(MaxListItems).ToList(), removed.Take(MaxListItems).ToList(), excluded, cut);
    }
}
