namespace TeamCityDiagnosticMcp.Core;

/// <summary>A verified allowlisted build configuration. The canonical ID is authoritative (SEC-044).</summary>
/// <param name="Alias">Caller-facing alias.</param>
/// <param name="CanonicalId">Public buildType ID resolved through the REST API.</param>
/// <param name="Url">Validated UI URL generated from the canonical ID.</param>
public sealed record AllowedConfiguration(string Alias, string CanonicalId, string Url);

/// <summary>Immutable canonical allowlist built once at startup.</summary>
public sealed class Allowlist
{
    private readonly IReadOnlyList<AllowedConfiguration> _all;
    private readonly Dictionary<string, AllowedConfiguration> _byAlias;
    private readonly Dictionary<string, AllowedConfiguration> _byId;

    /// <summary>Creates the allowlist; duplicate aliases or canonical IDs are rejected.</summary>
    /// <param name="configurations">Verified configurations.</param>
    /// <exception cref="StartupException">Duplicates or an empty list were supplied.</exception>
    public Allowlist(IEnumerable<AllowedConfiguration> configurations)
    {
        var list = configurations.ToList();
        if (list.Count == 0)
        {
            throw new StartupException("The allowlist is empty.");
        }

        _byAlias = new Dictionary<string, AllowedConfiguration>(StringComparer.OrdinalIgnoreCase);
        _byId = new Dictionary<string, AllowedConfiguration>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in list)
        {
            if (!_byAlias.TryAdd(item.Alias, item))
            {
                throw new StartupException("Duplicate alias in allowlist.");
            }

            if (!_byId.TryAdd(item.CanonicalId, item))
            {
                throw new StartupException("Duplicate canonical ID in allowlist (conflicting aliases).");
            }
        }

        _all = list.AsReadOnly();
    }

    /// <summary>All configurations in configuration order.</summary>
    public IReadOnlyList<AllowedConfiguration> All => _all;

    /// <summary>Looks a configuration up by alias (case-insensitive).</summary>
    /// <param name="alias">Alias.</param>
    /// <param name="configuration">Result.</param>
    /// <returns>True if found.</returns>
    public bool TryGetByAlias(string alias, out AllowedConfiguration configuration) => _byAlias.TryGetValue(alias, out configuration!);

    /// <summary>Looks a configuration up by canonical ID.</summary>
    /// <param name="id">Canonical ID.</param>
    /// <param name="configuration">Result.</param>
    /// <returns>True if found.</returns>
    public bool TryGetById(string id, out AllowedConfiguration configuration) => _byId.TryGetValue(id, out configuration!);
}

/// <summary>Holds the allowlist after successful startup validation; reads before activation fail closed.</summary>
public sealed class AllowlistHolder : IAllowlistAccessor
{
    private readonly object _gate = new();
    private Allowlist? _current;

    /// <inheritdoc />
    public Allowlist Current
    {
        get
        {
            lock (_gate)
            {
                return _current ?? throw new DiagnosticException(ErrorCode.InternalError, "The server has not completed startup validation.");
            }
        }
    }

    /// <summary>Activates the allowlist (called exactly once, after all entries verified).</summary>
    /// <param name="allowlist">The verified allowlist.</param>
    public void Activate(Allowlist allowlist)
    {
        lock (_gate)
        {
            if (_current is not null)
            {
                throw new InvalidOperationException("Allowlist already activated.");
            }

            _current = allowlist;
        }
    }
}

/// <summary>TeamCity server capabilities recorded by the startup probe (spec section 6).</summary>
/// <param name="Version">Reported TeamCity version string.</param>
/// <param name="TestOccurrences">Whether testOccurrences is supported.</param>
/// <param name="ProblemOccurrences">Whether problemOccurrences is supported.</param>
/// <param name="Agents">Whether compatible-agent queries are supported.</param>
public sealed record ServerCapabilities(string Version, bool TestOccurrences, bool ProblemOccurrences, bool Agents);

/// <summary>Holds the capability probe result.</summary>
public sealed class CapabilityHolder : ICapabilityAccessor
{
    private readonly object _gate = new();
    private ServerCapabilities? _current;

    /// <inheritdoc />
    public ServerCapabilities Current
    {
        get
        {
            lock (_gate)
            {
                return _current ?? new ServerCapabilities("unknown", false, false, false);
            }
        }
    }

    /// <summary>Stores the probe result.</summary>
    /// <param name="capabilities">Probe result.</param>
    public void Set(ServerCapabilities capabilities)
    {
        lock (_gate)
        {
            _current = capabilities;
        }
    }
}
