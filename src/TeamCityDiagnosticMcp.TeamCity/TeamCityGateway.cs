using System.Globalization;
using System.Text.Json;
using TeamCityDiagnosticMcp.Core;

namespace TeamCityDiagnosticMcp.TeamCity;

/// <summary>
/// Typed read-only gateway over <see cref="ITeamCityTransport"/>. Locators are built here from validated
/// components with explicit filtering (no reliance on TeamCity defaultFilter) and every field list is explicit.
/// Pagination uses only counts and offsets; <c>nextHref</c> values are never used or followed (SEC-017).
/// </summary>
public sealed class TeamCityGateway : ITeamCityGateway
{
    private const string BuildFields = "id,buildTypeId,number,status,state,statusText,branchName,defaultBranch,queuedDate,startDate,finishDate,personal,composite,failedToStart,canceledInfo(timestamp)";
    private const string DetailFields = BuildFields + ",agent(name),revisions(revision(version,vcsBranchName))";
    private const string PropertyFields = ",resultingProperties(property(name,value,type(rawValue)))";
    private const string SettingsFields =
        "id,paused,"
        + "steps(step(id,name,type,disabled,properties(property(name,value)))),"
        + "triggers(trigger(id,type,disabled,properties(property(name,value)))),"
        + "parameters(property(name,value,type(rawValue))),"
        + "snapshot-dependencies(snapshot-dependency(id,disabled,source-buildType(id))),"
        + "artifact-dependencies(artifact-dependency(id,disabled,source-buildType(id))),"
        + "vcs-root-entries(vcs-root-entry(checkout-rules,vcs-root(vcsName))),"
        + "agent-requirements(agent-requirement(id,type,disabled,properties(property(name,value))))";

    private readonly ITeamCityTransport _transport;

    /// <summary>Creates the gateway.</summary>
    /// <param name="transport">Hardened transport.</param>
    public TeamCityGateway(ITeamCityTransport transport)
    {
        _transport = transport;
    }

    /// <inheritdoc />
    public async Task<string> GetServerVersionAsync(CancellationToken cancellationToken)
    {
        using var doc = await _transport.GetJsonAsync(EndpointPolicy.Server, Query(("fields", "version,versionMajor,versionMinor")), cancellationToken).ConfigureAwait(false);
        return JsonHelpers.Str(doc.RootElement, "version") ?? throw JsonHelpers.Malformed();
    }

    /// <inheritdoc />
    public async Task<ResolvedBuildType> GetBuildTypeAsync(string buildTypeId, CancellationToken cancellationToken)
    {
        RequireId(buildTypeId);
        using var doc = await _transport.GetJsonAsync(EndpointPolicy.BuildType(buildTypeId), Query(("fields", "id,name")), cancellationToken).ConfigureAwait(false);
        var id = JsonHelpers.Str(doc.RootElement, "id") ?? throw JsonHelpers.Malformed();
        return new ResolvedBuildType(id, JsonHelpers.Str(doc.RootElement, "name") ?? id);
    }

    /// <inheritdoc />
    public async Task<bool> ProbeCapabilityAsync(OptionalCapability capability, string buildTypeId, CancellationToken cancellationToken)
    {
        RequireId(buildTypeId);
        var (path, locator) = capability switch
        {
            OptionalCapability.TestOccurrences => (EndpointPolicy.TestOccurrences, $"build:(buildType:(id:{buildTypeId})),count:1"),
            OptionalCapability.ProblemOccurrences => (EndpointPolicy.ProblemOccurrences, $"build:(buildType:(id:{buildTypeId})),count:1"),
            _ => (EndpointPolicy.Agents, $"compatible:(buildType:(id:{buildTypeId})),count:1")
        };

        try
        {
            using var doc = await _transport.GetJsonAsync(path, Query(("locator", locator), ("fields", "count")), cancellationToken).ConfigureAwait(false);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (DiagnosticException ex) when (ex.Code is ErrorCode.NotFound or ErrorCode.Forbidden || (ex.Code == ErrorCode.UpstreamUnavailable && !ex.Retryable))
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<BuildOwnership?> GetBuildOwnershipAsync(long buildId, CancellationToken cancellationToken)
    {
        try
        {
            using var doc = await _transport.GetJsonAsync(EndpointPolicy.Build(buildId), Query(("fields", "id,buildTypeId,branchName")), cancellationToken).ConfigureAwait(false);
            var id = JsonHelpers.Long(doc.RootElement, "id");
            var type = JsonHelpers.Str(doc.RootElement, "buildTypeId");
            if (id is null || type is null)
            {
                return null;
            }

            return new BuildOwnership(id.Value, type, JsonHelpers.Str(doc.RootElement, "branchName"));
        }
        catch (DiagnosticException ex) when (ex.Code is ErrorCode.NotFound or ErrorCode.Forbidden)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<BuildSummary>> ListBuildsAsync(BuildListQuery query, CancellationToken cancellationToken)
    {
        var locator = BuildLocator(query);
        using var doc = await _transport.GetJsonAsync(
            EndpointPolicy.Builds,
            Query(("locator", locator), ("fields", "count,build(" + BuildFields + ")")),
            cancellationToken).ConfigureAwait(false);
        return JsonHelpers.Items(doc.RootElement, "build").Select(ParseBuild).ToList();
    }

    /// <inheritdoc />
    public async Task<BuildDetails?> GetBuildDetailsAsync(long buildId, bool includeProperties, CancellationToken cancellationToken)
    {
        try
        {
            var fields = includeProperties ? DetailFields + PropertyFields : DetailFields;
            using var doc = await _transport.GetJsonAsync(EndpointPolicy.Build(buildId), Query(("fields", fields)), cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            var summary = ParseBuild(root);
            var agent = JsonHelpers.Obj(root, "agent") is { } a ? JsonHelpers.Str(a, "name") : null;
            var revisions = JsonHelpers.Nested(root, "revisions", "revision")
                .Select(r => new { Version = JsonHelpers.Str(r, "version"), Branch = JsonHelpers.Str(r, "vcsBranchName") })
                .Where(r => r.Version is not null)
                .Select(r => new RevisionInfo(r.Version!, r.Branch))
                .ToList();
            var properties = new List<NameValue>();
            var propertiesAvailable = false;
            if (includeProperties && JsonHelpers.Has(root, "resultingProperties"))
            {
                propertiesAvailable = true;
                properties = JsonHelpers.Properties(root, "resultingProperties");
            }

            return new BuildDetails(summary, agent, revisions, properties, propertiesAvailable);
        }
        catch (DiagnosticException ex) when (ex.Code is ErrorCode.NotFound or ErrorCode.Forbidden)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<BuildProblem>> GetBuildProblemsAsync(long buildId, int count, CancellationToken cancellationToken)
    {
        var locator = $"build:(id:{buildId.ToString(CultureInfo.InvariantCulture)}),count:{Bound(count).ToString(CultureInfo.InvariantCulture)}";
        using var doc = await _transport.GetJsonAsync(
            EndpointPolicy.ProblemOccurrences,
            Query(("locator", locator), ("fields", "count,problemOccurrence(id,type,identity,details)")),
            cancellationToken).ConfigureAwait(false);
        return JsonHelpers.Items(doc.RootElement, "problemOccurrence")
            .Select(p => new BuildProblem(JsonHelpers.Str(p, "type") ?? "unknown", JsonHelpers.Str(p, "identity"), JsonHelpers.Str(p, "details")))
            .ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TestOccurrence>> GetFailedTestsAsync(long buildId, int start, int count, CancellationToken cancellationToken)
    {
        var locator = $"build:(id:{buildId.ToString(CultureInfo.InvariantCulture)}),status:FAILURE,count:{Bound(count).ToString(CultureInfo.InvariantCulture)},start:{Math.Max(0, start).ToString(CultureInfo.InvariantCulture)}";
        using var doc = await _transport.GetJsonAsync(
            EndpointPolicy.TestOccurrences,
            Query(("locator", locator), ("fields", "count,testOccurrence(id,name,status,duration,details,muted,ignored)")),
            cancellationToken).ConfigureAwait(false);
        return JsonHelpers.Items(doc.RootElement, "testOccurrence")
            .Select(t => new TestOccurrence(
                JsonHelpers.Str(t, "name") ?? "(unnamed test)",
                JsonHelpers.Str(t, "status") ?? "UNKNOWN",
                JsonHelpers.Str(t, "details"),
                JsonHelpers.Long(t, "duration"),
                JsonHelpers.Bool(t, "muted"),
                JsonHelpers.Bool(t, "ignored")))
            .ToList();
    }

    /// <inheritdoc />
    public async Task<LogResult> ReadBuildLogAsync(long buildId, LogRequest request, CancellationToken cancellationToken)
    {
        var lines = new List<LogLine>();
        var lineNumber = 0;
        var nextLine = request.StartLine;
        var more = false;
        var selector = request.Selector;

        var stream = await _transport.StreamLinesAsync(
            EndpointPolicy.BuildLog,
            Query(("buildId", buildId.ToString(CultureInfo.InvariantCulture))),
            LimitsOptions.MaxLineChars,
            request.MaxScanBytes,
            (text, truncated) =>
            {
                lineNumber++;
                var accepted = selector.Accept(text);
                if (lineNumber < request.StartLine)
                {
                    return true;
                }

                if (!accepted)
                {
                    nextLine = lineNumber + 1;
                    return true;
                }

                if (lines.Count >= request.MaxLines)
                {
                    more = true;
                    nextLine = lineNumber;
                    return false;
                }

                lines.Add(new LogLine(lineNumber, text, truncated, selector.CurrentStepIndex, selector.CurrentStepName));
                nextLine = lineNumber + 1;
                return true;
            },
            cancellationToken).ConfigureAwait(false);

        return new LogResult(lines, nextLine, more, stream.ByteLimitReached);
    }

    /// <inheritdoc />
    public async Task<RawBuildTypeSettings> GetBuildTypeSettingsAsync(string buildTypeId, CancellationToken cancellationToken)
    {
        RequireId(buildTypeId);
        using var doc = await _transport.GetJsonAsync(EndpointPolicy.BuildType(buildTypeId), Query(("fields", SettingsFields)), cancellationToken).ConfigureAwait(false);
        var root = doc.RootElement;
        var id = JsonHelpers.Str(root, "id") ?? throw JsonHelpers.Malformed();
        var unavailable = new List<string>();

        List<RawSettingsEntry> Entries(string container, string item, string label)
        {
            if (!JsonHelpers.Has(root, container))
            {
                unavailable.Add(label);
                return new List<RawSettingsEntry>();
            }

            return JsonHelpers.Nested(root, container, item)
                .Select(e => new RawSettingsEntry(
                    JsonHelpers.Str(e, "id"),
                    JsonHelpers.Str(e, "name"),
                    JsonHelpers.Str(e, "type"),
                    JsonHelpers.Bool(e, "disabled") ?? false,
                    JsonHelpers.Properties(e)))
                .ToList();
        }

        var steps = Entries("steps", "step", "steps");
        var triggers = Entries("triggers", "trigger", "triggers");
        var requirements = Entries("agent-requirements", "agent-requirement", "agentRequirements");

        var parameters = new List<NameValue>();
        if (JsonHelpers.Has(root, "parameters"))
        {
            parameters = JsonHelpers.Properties(root, "parameters").ToList();
        }
        else
        {
            unavailable.Add("parameters");
        }

        var dependencies = new List<RawDependency>();
        foreach (var (container, item, kind) in new[] { ("snapshot-dependencies", "snapshot-dependency", "snapshot"), ("artifact-dependencies", "artifact-dependency", "artifact") })
        {
            if (!JsonHelpers.Has(root, container))
            {
                unavailable.Add(kind + "Dependencies");
                continue;
            }

            foreach (var dependency in JsonHelpers.Nested(root, container, item))
            {
                var source = JsonHelpers.Obj(dependency, "source-buildType") is { } s ? JsonHelpers.Str(s, "id") : null;
                dependencies.Add(new RawDependency(kind, JsonHelpers.Bool(dependency, "disabled") ?? false, source));
            }
        }

        var vcs = new List<RawVcsEntry>();
        if (JsonHelpers.Has(root, "vcs-root-entries"))
        {
            foreach (var entry in JsonHelpers.Nested(root, "vcs-root-entries", "vcs-root-entry"))
            {
                var vcsType = JsonHelpers.Obj(entry, "vcs-root") is { } r ? JsonHelpers.Str(r, "vcsName") : null;
                vcs.Add(new RawVcsEntry(vcsType, JsonHelpers.Str(entry, "checkout-rules")));
            }
        }
        else
        {
            unavailable.Add("vcsRoots");
        }

        return new RawBuildTypeSettings(id, JsonHelpers.Bool(root, "paused"), steps, triggers, parameters, dependencies, vcs, requirements, null, unavailable);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetCompatibleAgentNamesAsync(string buildTypeId, int count, CancellationToken cancellationToken)
    {
        RequireId(buildTypeId);
        var locator = $"compatible:(buildType:(id:{buildTypeId})),count:{Bound(count).ToString(CultureInfo.InvariantCulture)}";
        using var doc = await _transport.GetJsonAsync(
            EndpointPolicy.Agents,
            Query(("locator", locator), ("fields", "count,agent(name)")),
            cancellationToken).ConfigureAwait(false);
        return JsonHelpers.Items(doc.RootElement, "agent")
            .Select(a => JsonHelpers.Str(a, "name"))
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => n!)
            .ToList();
    }

    private static int Bound(int count) => Math.Clamp(count, 1, LimitsOptions.PageSizeHardMax + 1);

    private static void RequireId(string id)
    {
        if (!TeamCityUrlPolicy.IsValidId(id))
        {
            throw new DiagnosticException(ErrorCode.InternalError, "An internal identifier failed validation.");
        }
    }

    private static string BuildLocator(BuildListQuery query)
    {
        RequireId(query.BuildTypeId);
        if (query.State is not ("any" or "finished"))
        {
            throw new DiagnosticException(ErrorCode.InternalError, "An internal state filter failed validation.");
        }

        if (query.Status is not null and not ("SUCCESS" or "FAILURE" or "ERROR"))
        {
            throw new DiagnosticException(ErrorCode.InternalError, "An internal status filter failed validation.");
        }

        var parts = new List<string> { $"buildType:(id:{query.BuildTypeId})" };
        parts.Add(query.Branch.Mode switch
        {
            BranchMode.Named => "branch:(name:" + (InputValidator.OptionalBranch(query.Branch.Name) ?? throw Invalid()) + ")",
            BranchMode.All => "branch:(default:any)",
            _ => "branch:(default:true)"
        });
        parts.Add("state:" + query.State);
        if (query.Status is not null)
        {
            parts.Add("status:" + query.Status);
        }

        parts.Add("canceled:any");
        parts.Add("failedToStart:any");
        parts.Add("personal:false");
        parts.Add("defaultFilter:false");
        parts.Add("count:" + Math.Clamp(query.Count, 1, LimitsOptions.PageSizeHardMax).ToString(CultureInfo.InvariantCulture));
        parts.Add("start:" + Math.Max(0, query.Start).ToString(CultureInfo.InvariantCulture));
        return string.Join(',', parts);

        static DiagnosticException Invalid() => new(ErrorCode.InternalError, "An internal branch filter failed validation.");
    }

    private static BuildSummary ParseBuild(JsonElement element)
    {
        var id = JsonHelpers.Long(element, "id") ?? throw JsonHelpers.Malformed();
        var buildTypeId = JsonHelpers.Str(element, "buildTypeId") ?? throw JsonHelpers.Malformed();
        return new BuildSummary(
            id,
            JsonHelpers.Str(element, "number"),
            buildTypeId,
            JsonHelpers.Str(element, "state") ?? "unknown",
            JsonHelpers.Str(element, "status") ?? "UNKNOWN",
            JsonHelpers.Str(element, "statusText"),
            JsonHelpers.Str(element, "branchName"),
            JsonHelpers.Bool(element, "defaultBranch"),
            JsonHelpers.Bool(element, "personal") ?? false,
            JsonHelpers.Bool(element, "composite"),
            JsonHelpers.Has(element, "canceledInfo"),
            JsonHelpers.Bool(element, "failedToStart") ?? false,
            JsonHelpers.Date(element, "queuedDate"),
            JsonHelpers.Date(element, "startDate"),
            JsonHelpers.Date(element, "finishDate"));
    }

    private static IReadOnlyList<KeyValuePair<string, string>> Query(params (string Key, string Value)[] pairs)
        => pairs.Select(p => new KeyValuePair<string, string>(p.Key, p.Value)).ToList();
}
