using Microsoft.Extensions.Logging;

namespace TeamCityDiagnosticMcp.Core;

/// <summary>
/// The single authorization service (SEC-001..004, SEC-043, SEC-049). Missing, unauthorized and foreign
/// identifiers produce the same outward NOT_FOUND; only the sanitized internal audit log distinguishes them.
/// </summary>
public sealed class BuildAuthorizationService : IBuildAuthorizationService
{
    private readonly IAllowlistAccessor _allowlist;
    private readonly ITeamCityGateway _gateway;
    private readonly ILogger<BuildAuthorizationService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="allowlist">Allowlist accessor.</param>
    /// <param name="gateway">Gateway (used only for minimal ownership lookups).</param>
    /// <param name="logger">Audit logger.</param>
    public BuildAuthorizationService(IAllowlistAccessor allowlist, ITeamCityGateway gateway, ILogger<BuildAuthorizationService> logger)
    {
        _allowlist = allowlist;
        _gateway = gateway;
        _logger = logger;
    }

    /// <inheritdoc />
    public IReadOnlyList<AllowedConfiguration> ListConfigurations() => _allowlist.Current.All;

    /// <inheritdoc />
    public AllowedConfiguration ResolveAlias(string? alias)
    {
        var value = InputValidator.RequireAlias(alias);
        if (_allowlist.Current.TryGetByAlias(value, out var configuration))
        {
            return configuration;
        }

        _logger.LogInformation("Authorization denied: unknown alias.");
        throw DiagnosticException.NotFound();
    }

    /// <inheritdoc />
    public async Task<AuthorizedBuild> AuthorizeBuildAsync(long buildId, CancellationToken cancellationToken)
    {
        InputValidator.RequireId(buildId, "buildId");
        BuildOwnership? ownership;
        try
        {
            ownership = await _gateway.GetBuildOwnershipAsync(buildId, cancellationToken).ConfigureAwait(false);
        }
        catch (DiagnosticException ex) when (ex.Code is ErrorCode.NotFound or ErrorCode.Forbidden)
        {
            ownership = null;
        }

        if (ownership is null || ownership.Id != buildId)
        {
            _logger.LogInformation("Authorization denied: build not visible.");
            throw DiagnosticException.NotFound();
        }

        if (!_allowlist.Current.TryGetById(ownership.BuildTypeId, out var configuration))
        {
            _logger.LogInformation("Authorization denied: build outside the allowlist.");
            throw DiagnosticException.NotFound();
        }

        return new AuthorizedBuild(configuration, ownership);
    }

    /// <inheritdoc />
    public void EnsureOwned(AllowedConfiguration configuration, string? responseBuildTypeId)
    {
        if (!string.Equals(configuration.CanonicalId, responseBuildTypeId, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Response ownership validation failed; response withheld.");
            throw DiagnosticException.NotFound();
        }
    }
}
