using Microsoft.Extensions.Logging;
using TeamCityDiagnosticMcp.Core;

namespace TeamCityDiagnosticMcp.TeamCity;

/// <summary>
/// Startup validation (spec section 4): resolves every configured URL to a canonical buildType ID through narrow
/// REST calls, verifies access, probes optional capabilities, and only then activates the allowlist.
/// Any failure aborts startup without partial activation (R-006, SEC-011).
/// </summary>
public sealed class StartupInitializer
{
    private readonly ServerConfiguration _configuration;
    private readonly ITeamCityGateway _gateway;
    private readonly AllowlistHolder _allowlist;
    private readonly CapabilityHolder _capabilities;
    private readonly ILogger<StartupInitializer> _logger;

    /// <summary>Creates the initializer.</summary>
    /// <param name="configuration">Validated configuration.</param>
    /// <param name="gateway">Gateway.</param>
    /// <param name="allowlist">Allowlist holder to activate.</param>
    /// <param name="capabilities">Capability holder to fill.</param>
    /// <param name="logger">Logger (STDERR).</param>
    public StartupInitializer(ServerConfiguration configuration, ITeamCityGateway gateway, AllowlistHolder allowlist, CapabilityHolder capabilities, ILogger<StartupInitializer> logger)
    {
        _configuration = configuration;
        _gateway = gateway;
        _allowlist = allowlist;
        _capabilities = capabilities;
        _logger = logger;
    }

    /// <summary>Runs startup validation.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the allowlist is active.</returns>
    /// <exception cref="StartupException">Validation failed; nothing was activated.</exception>
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        string version;
        try
        {
            version = await _gateway.GetServerVersionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DiagnosticException ex)
        {
            throw new StartupException($"TeamCity server check failed ({ex.Code.ToWire()}): {ex.Message}");
        }

        var resolved = new List<AllowedConfiguration>();
        foreach (var entry in _configuration.BuildConfigurations)
        {
            ResolvedBuildType buildType;
            try
            {
                buildType = await _gateway.GetBuildTypeAsync(entry.CandidateId, cancellationToken).ConfigureAwait(false);
            }
            catch (DiagnosticException ex)
            {
                throw new StartupException($"Build configuration '{entry.Name}' could not be verified ({ex.Code.ToWire()}). Check the URL and the token's view permissions.");
            }

            if (!string.Equals(buildType.Id, entry.CandidateId, StringComparison.OrdinalIgnoreCase) || !TeamCityUrlPolicy.IsValidId(buildType.Id))
            {
                throw new StartupException($"Build configuration '{entry.Name}' resolved to a different canonical ID than its URL; refusing to start.");
            }

            resolved.Add(new AllowedConfiguration(entry.Name, buildType.Id, _configuration.Urls.BuildTypeUrl(buildType.Id)));
        }

        var allowlist = new Allowlist(resolved);
        var tests = true;
        var problems = true;
        var agents = true;
        foreach (var config in resolved)
        {
            try
            {
                tests &= await _gateway.ProbeCapabilityAsync(OptionalCapability.TestOccurrences, config.CanonicalId, cancellationToken).ConfigureAwait(false);
                problems &= await _gateway.ProbeCapabilityAsync(OptionalCapability.ProblemOccurrences, config.CanonicalId, cancellationToken).ConfigureAwait(false);
                agents &= await _gateway.ProbeCapabilityAsync(OptionalCapability.Agents, config.CanonicalId, cancellationToken).ConfigureAwait(false);
            }
            catch (DiagnosticException ex)
            {
                throw new StartupException($"Capability probe failed ({ex.Code.ToWire()}).");
            }
        }

        _capabilities.Set(new ServerCapabilities(version, tests, problems, agents));
        _allowlist.Activate(allowlist);
        _logger.LogInformation(
            "Startup validated {Count} configuration(s); TeamCity {Version}; tests={Tests} problems={Problems} agents={Agents}",
            resolved.Count, version, tests, problems, agents);
    }
}
