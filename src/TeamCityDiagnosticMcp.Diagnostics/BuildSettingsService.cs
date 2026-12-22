using TeamCityDiagnosticMcp.Core;

namespace TeamCityDiagnosticMcp.Diagnostics;

/// <summary>A sanitized step, trigger or requirement.</summary>
/// <param name="Id">Entry ID.</param>
/// <param name="Name">Entry name.</param>
/// <param name="Type">Runner, trigger or requirement type.</param>
/// <param name="Disabled">Whether disabled.</param>
/// <param name="Properties">Properties with secret values withheld.</param>
public sealed record SettingsEntryView(string? Id, string? Name, string? Type, bool Disabled, IReadOnlyList<NameValue> Properties);

/// <summary>A dependency; foreign configurations are reduced to a generic marker (SEC-004).</summary>
/// <param name="Kind">snapshot or artifact.</param>
/// <param name="Disabled">Whether disabled.</param>
/// <param name="InScope">Whether the source is an allowlisted configuration.</param>
/// <param name="ConfigurationAlias">Alias, only when in scope.</param>
/// <param name="ConfigurationId">Canonical ID, only when in scope.</param>
public sealed record DependencyView(string Kind, bool Disabled, bool InScope, string? ConfigurationAlias, string? ConfigurationId);

/// <summary>Sanitized effective settings of an allowlisted configuration (R-003).</summary>
public sealed class BuildSettingsService
{
    private const int MaxAgents = 50;

    private readonly IBuildAuthorizationService _authorization;
    private readonly IAllowlistAccessor _allowlist;
    private readonly ITeamCityGateway _gateway;
    private readonly ICapabilityAccessor _capabilities;
    private readonly TeamCityUrlPolicy _urls;

    /// <summary>Creates the service.</summary>
    /// <param name="authorization">Authorization service.</param>
    /// <param name="allowlist">Allowlist accessor (used to decide whether dependency sources are in scope).</param>
    /// <param name="gateway">Gateway.</param>
    /// <param name="capabilities">Capability accessor.</param>
    /// <param name="urls">URL policy.</param>
    public BuildSettingsService(IBuildAuthorizationService authorization, IAllowlistAccessor allowlist, ITeamCityGateway gateway, ICapabilityAccessor capabilities, TeamCityUrlPolicy urls)
    {
        _authorization = authorization;
        _allowlist = allowlist;
        _gateway = gateway;
        _capabilities = capabilities;
        _urls = urls;
    }

    /// <summary>Returns sanitized effective settings (AC-CONF-001..003).</summary>
    /// <param name="alias">Configuration alias.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Result.</returns>
    public async Task<ToolResult> GetSettingsAsync(string? alias, CancellationToken cancellationToken)
    {
        var config = _authorization.ResolveAlias(alias);
        var raw = await _gateway.GetBuildTypeSettingsAsync(config.CanonicalId, cancellationToken).ConfigureAwait(false);
        _authorization.EnsureOwned(config, raw.Id);

        var unavailable = new List<string>(raw.UnavailableFields);
        IReadOnlyList<string>? agents = null;
        if (_capabilities.Current.Agents)
        {
            try
            {
                agents = await _gateway.GetCompatibleAgentNamesAsync(config.CanonicalId, MaxAgents, cancellationToken).ConfigureAwait(false);
            }
            catch (DiagnosticException ex) when (ex.Code is ErrorCode.UnsupportedCapability or ErrorCode.NotFound or ErrorCode.Forbidden
                || (ex.Code == ErrorCode.UpstreamUnavailable && !ex.Retryable))
            {
                unavailable.Add("compatibleAgents");
            }
        }
        else
        {
            unavailable.Add("compatibleAgents");
        }

        var dependencies = new List<DependencyView>();
        var foreign = 0;
        foreach (var dependency in raw.Dependencies)
        {
            if (dependency.SourceBuildTypeId is not null && _allowlist.Current.TryGetById(dependency.SourceBuildTypeId, out var source))
            {
                dependencies.Add(new DependencyView(dependency.Kind, dependency.Disabled, true, source.Alias, source.CanonicalId));
            }
            else
            {
                foreign++;
                dependencies.Add(new DependencyView(dependency.Kind, dependency.Disabled, false, null, null));
            }
        }

        var warnings = new List<string>
        {
            "Inherited-from (template or parent project) provenance is intentionally not returned.",
            "Secret and secure parameter values are withheld; VCS root URLs and branch specifications are not retrieved."
        };
        if (foreign > 0)
        {
            warnings.Add($"{foreign} dependency reference(s) point outside the configured scope and are reported only as generic markers.");
        }

        var data = new
        {
            configuration = new { alias = config.Alias, canonicalId = config.CanonicalId, paused = raw.Paused },
            steps = raw.Steps.Select(ToView).ToList(),
            triggers = raw.Triggers.Select(ToView).ToList(),
            parameters = raw.Parameters,
            dependencies,
            vcs = raw.VcsEntries,
            agentRequirements = raw.AgentRequirements.Select(ToView).ToList(),
            compatibleAgents = agents
        };

        return new ToolResult(
            data,
            new SourceInfo(_urls.ServerAlias, config.CanonicalId, null, _urls.EnsureUiUrl(config.Url)),
            CompletenessFactory.Create(unavailable.Count > 0 ? CompletenessState.Partial : CompletenessState.Complete, false, null, unavailable),
            warnings);
    }

    private static SettingsEntryView ToView(RawSettingsEntry entry) => new(entry.Id, entry.Name, entry.Type, entry.Disabled, entry.Properties);
}
