using System.Text.Json;
using System.Text.RegularExpressions;

namespace TeamCityDiagnosticMcp.Core;

/// <summary>One configured build configuration entry after local validation.</summary>
/// <param name="Name">Caller-facing alias.</param>
/// <param name="Url">Configured URL.</param>
/// <param name="CandidateId">Candidate canonical ID parsed from the URL; verified against TeamCity at startup.</param>
public sealed record ConfiguredBuildConfiguration(string Name, string Url, string CandidateId);

/// <summary>Validated server configuration (spec section 4).</summary>
/// <param name="Urls">Origin lock and URL policy.</param>
/// <param name="BuildConfigurations">Allowlisted entries.</param>
/// <param name="Limits">Operational limits.</param>
public sealed record ServerConfiguration(TeamCityUrlPolicy Urls, IReadOnlyList<ConfiguredBuildConfiguration> BuildConfigurations, LimitsOptions Limits);

/// <summary>Holds the TeamCity token read from the process environment only (SEC-007).</summary>
public sealed class TeamCityCredentials
{
    /// <summary>Name of the environment variable that carries the token.</summary>
    public const string TokenVariable = "TEAMCITY_TOKEN";

    private readonly string _token;

    /// <summary>Creates credentials from a token.</summary>
    /// <param name="token">The bearer token.</param>
    public TeamCityCredentials(string token)
    {
        _token = token;
    }

    /// <summary>The raw token. Never log or serialize it.</summary>
    public string Token => _token;

    /// <summary>Reads and validates the token from the environment.</summary>
    /// <param name="getEnvironmentVariable">Environment accessor.</param>
    /// <returns>The credentials.</returns>
    /// <exception cref="StartupException">The token is missing or malformed.</exception>
    public static TeamCityCredentials FromEnvironment(Func<string, string?> getEnvironmentVariable)
    {
        var token = getEnvironmentVariable(TokenVariable);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new StartupException($"The {TokenVariable} environment variable is not set.");
        }

        token = token.Trim();
        if (token.Length > 1024 || token.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            throw new StartupException($"The {TokenVariable} environment variable has an invalid format.");
        }

        return new TeamCityCredentials(token);
    }

    /// <inheritdoc />
    public override string ToString() => "TeamCityCredentials([REDACTED])";
}

/// <summary>Strict configuration loader: unknown keys, duplicates and secrets in JSON are rejected (R-006).</summary>
public static class ConfigurationLoader
{
    /// <summary>The only supported configuration schema version.</summary>
    public const int SupportedSchemaVersion = 1;

    private static readonly Regex SecretKeyRegex = new(
        "token|password|passwd|secret|apikey|api_key|credential|authorization",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    /// <summary>Loads and validates a configuration file.</summary>
    /// <param name="path">Absolute path of the JSON file.</param>
    /// <param name="allowInsecureHttp">DEBUG-only loopback http allowance.</param>
    /// <returns>The validated configuration.</returns>
    /// <exception cref="StartupException">The file is missing or invalid.</exception>
    public static ServerConfiguration LoadFile(string path, bool allowInsecureHttp = false)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            throw new StartupException("Configuration file was not found. Set TEAMCITY_MCP_CONFIG or pass --config <path>.");
        }

        var info = new FileInfo(path);
        if (info.Length > 256 * 1024)
        {
            throw new StartupException("Configuration file is unexpectedly large.");
        }

        return Parse(File.ReadAllText(path), allowInsecureHttp);
    }

    /// <summary>Parses and validates configuration JSON.</summary>
    /// <param name="json">The JSON text.</param>
    /// <param name="allowInsecureHttp">DEBUG-only loopback http allowance.</param>
    /// <returns>The validated configuration.</returns>
    /// <exception cref="StartupException">The configuration is invalid.</exception>
    public static ServerConfiguration Parse(string json, bool allowInsecureHttp = false)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false,
                MaxDepth = 16
            });
        }
        catch (JsonException)
        {
            throw new StartupException("Configuration is not valid JSON.");
        }

        using (document)
        {
            var root = document.RootElement;
            EnsureObject(root, "$");
            CheckKeys(root, "$", "schemaVersion", "TeamCity", "Limits");

            if (!root.TryGetProperty("schemaVersion", out var versionElement)
                || versionElement.ValueKind != JsonValueKind.Number
                || !versionElement.TryGetInt32(out var version))
            {
                throw new StartupException("Configuration requires an integer schemaVersion.");
            }

            if (version != SupportedSchemaVersion)
            {
                throw new StartupException($"Unsupported configuration schemaVersion {version}; this version supports {SupportedSchemaVersion}. Update the configuration or upgrade the server.");
            }

            if (!root.TryGetProperty("TeamCity", out var teamCity))
            {
                throw new StartupException("Configuration requires a TeamCity section.");
            }

            EnsureObject(teamCity, "TeamCity");
            CheckKeys(teamCity, "TeamCity", "ServerUrl", "BuildConfigurations");

            var serverUrl = RequireString(teamCity, "ServerUrl", "TeamCity.ServerUrl");
            var urls = TeamCityUrlPolicy.Create(serverUrl, allowInsecureHttp);

            if (!teamCity.TryGetProperty("BuildConfigurations", out var configs) || configs.ValueKind != JsonValueKind.Array)
            {
                throw new StartupException("TeamCity.BuildConfigurations must be a non-empty array.");
            }

            var entries = new List<ConfiguredBuildConfiguration>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var index = 0;
            foreach (var item in configs.EnumerateArray())
            {
                var where = $"TeamCity.BuildConfigurations[{index}]";
                EnsureObject(item, where);
                CheckKeys(item, where, "Name", "Url");
                var name = RequireString(item, "Name", where + ".Name");
                if (name.Length is < 1 or > 100 || name.Any(char.IsControl))
                {
                    throw new StartupException($"{where}.Name must be 1-100 printable characters.");
                }

                var url = RequireString(item, "Url", where + ".Url");
                string id;
                try
                {
                    id = urls.ParseConfigurationUrl(url, allowInsecureHttp);
                }
                catch (StartupException ex)
                {
                    throw new StartupException($"{where}: {ex.Message}");
                }

                if (!names.Add(name))
                {
                    throw new StartupException($"{where}.Name duplicates another entry (names are compared case-insensitively).");
                }

                if (!ids.Add(id))
                {
                    throw new StartupException($"{where}.Url duplicates the canonical ID of another entry.");
                }

                entries.Add(new ConfiguredBuildConfiguration(name, url, id));
                index++;
                if (index > 200)
                {
                    throw new StartupException("Too many build configurations (maximum 200).");
                }
            }

            if (entries.Count == 0)
            {
                throw new StartupException("TeamCity.BuildConfigurations must not be empty.");
            }

            var limits = LimitsOptions.Defaults;
            if (root.TryGetProperty("Limits", out var limitsElement))
            {
                limits = ParseLimits(limitsElement);
            }

            return new ServerConfiguration(urls, entries, limits);
        }
    }

    private static LimitsOptions ParseLimits(JsonElement element)
    {
        EnsureObject(element, "Limits");
        CheckKeys(element, "Limits", LimitsOptions.Descriptors.Select(d => d.Key).ToArray());
        var limits = LimitsOptions.Defaults;
        foreach (var property in element.EnumerateObject())
        {
            var descriptor = LimitsOptions.Descriptors.First(d => string.Equals(d.Key, property.Name, StringComparison.OrdinalIgnoreCase));
            if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out var value) || value < 1 || value > descriptor.HardMax)
            {
                throw new StartupException($"Limits.{descriptor.Key} must be an integer between 1 and {descriptor.HardMax}.");
            }

            limits = descriptor.Apply(limits, value);
        }

        return limits;
    }

    private static void EnsureObject(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new StartupException($"{where} must be a JSON object.");
        }
    }

    private static void CheckKeys(JsonElement element, string where, params string[] allowed)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                throw new StartupException($"{where} contains a duplicate key.");
            }

            if (!allowed.Contains(property.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (SecretKeyRegex.IsMatch(property.Name))
                {
                    throw new StartupException($"{where} contains a credential-like key; secrets must never appear in configuration (use the {TeamCityCredentials.TokenVariable} environment variable).");
                }

                throw new StartupException($"{where} contains an unknown key.");
            }
        }
    }

    private static string RequireString(JsonElement element, string property, string where)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw new StartupException($"{where} is required and must be a string.");
        }

        return value.GetString() ?? string.Empty;
    }
}
