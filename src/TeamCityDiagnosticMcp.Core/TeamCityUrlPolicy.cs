using System.Text.RegularExpressions;

namespace TeamCityDiagnosticMcp.Core;

/// <summary>
/// Origin lock and strict URL validation (SEC-012, SEC-013, SEC-015, SEC-017).
/// All API URLs are built here from validated components; callers never supply absolute URLs.
/// </summary>
public sealed class TeamCityUrlPolicy
{
    private const string BuildConfigurationSegment = "/buildConfiguration/";
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    private static readonly Regex IdRegex = new(@"^[A-Za-z][A-Za-z0-9_]{0,199}$", RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex BasePathRegex = new(@"^(/[A-Za-z0-9._~\-]+)+$", RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex ViewTypeQueryRegex = new(@"^\?buildTypeId=([A-Za-z][A-Za-z0-9_]{0,199})$", RegexOptions.CultureInvariant, RegexTimeout);

    private readonly Regex _uiPathRegex;

    private TeamCityUrlPolicy(Uri origin, string basePath)
    {
        Origin = origin;
        BasePath = basePath;
        OriginString = origin.GetLeftPart(UriPartial.Authority);
        _uiPathRegex = new Regex(
            "^" + Regex.Escape(basePath) + @"/(buildConfiguration/[A-Za-z][A-Za-z0-9_]{0,199}(/[0-9]{1,19})?|viewLog\.html|viewType\.html)$",
            RegexOptions.CultureInvariant,
            RegexTimeout);
    }

    /// <summary>The configured origin (scheme, host, port).</summary>
    public Uri Origin { get; }

    /// <summary>Optional approved base path without trailing slash; empty when the server is at the root.</summary>
    public string BasePath { get; }

    /// <summary>Origin as <c>scheme://authority</c> without trailing slash.</summary>
    public string OriginString { get; }

    /// <summary>Host name used as the server alias in result provenance.</summary>
    public string ServerAlias => Origin.Host;

    /// <summary>Validates and creates the policy from the configured server URL.</summary>
    /// <param name="serverUrl">HTTPS origin plus optional approved base path.</param>
    /// <param name="allowInsecureHttp">Only honoured for loopback hosts and only in DEBUG builds (SEC-013).</param>
    /// <returns>The policy.</returns>
    /// <exception cref="StartupException">The URL is invalid.</exception>
    public static TeamCityUrlPolicy Create(string serverUrl, bool allowInsecureHttp = false)
    {
        ValidateRaw(serverUrl, "TeamCity.ServerUrl", allowQuery: false);
        if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri))
        {
            throw new StartupException("TeamCity.ServerUrl is not a valid absolute URL.");
        }

        EnsureScheme(uri, allowInsecureHttp, "TeamCity.ServerUrl");
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new StartupException("TeamCity.ServerUrl must not contain user information.");
        }

        if (string.IsNullOrEmpty(uri.Host))
        {
            throw new StartupException("TeamCity.ServerUrl must contain a host name.");
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        if (path.Length > 0)
        {
            if (!BasePathRegex.IsMatch(path) || path.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(s => s is "." or ".."))
            {
                throw new StartupException("TeamCity.ServerUrl base path contains unsupported characters or traversal segments.");
            }
        }

        var origin = new Uri(uri.GetLeftPart(UriPartial.Authority));
        return new TeamCityUrlPolicy(origin, path);
    }

    /// <summary>Parses a configured build configuration URL into a candidate canonical buildType ID.</summary>
    /// <param name="url">URL from configuration.</param>
    /// <param name="allowInsecureHttp">DEBUG-only loopback http allowance.</param>
    /// <returns>The candidate ID; it must still be verified through the REST API at startup.</returns>
    /// <exception cref="StartupException">The URL is not an acceptable configuration URL.</exception>
    public string ParseConfigurationUrl(string url, bool allowInsecureHttp = false)
    {
        ValidateRaw(url, "Build configuration URL", allowQuery: true);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            throw new StartupException("Build configuration URL is not a valid absolute URL.");
        }

        EnsureScheme(uri, allowInsecureHttp, "Build configuration URL");
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new StartupException("Build configuration URL must not contain user information.");
        }

        if (!SameOrigin(uri))
        {
            throw new StartupException("Build configuration URL must use the configured TeamCity origin.");
        }

        var path = uri.AbsolutePath;
        if (path.Contains("//", StringComparison.Ordinal))
        {
            throw new StartupException("Build configuration URL contains an empty path segment.");
        }

        if (BasePath.Length > 0)
        {
            if (!path.StartsWith(BasePath + "/", StringComparison.Ordinal))
            {
                throw new StartupException("Build configuration URL is outside the configured base path.");
            }

            path = path[BasePath.Length..];
        }

        if (path.StartsWith(BuildConfigurationSegment, StringComparison.Ordinal))
        {
            if (!string.IsNullOrEmpty(uri.Query))
            {
                throw new StartupException("Build configuration URL must not contain a query string; remove it and retry.");
            }

            var id = path[BuildConfigurationSegment.Length..].TrimEnd('/');
            return RequireId(id);
        }

        if (path == "/viewType.html")
        {
            var match = ViewTypeQueryRegex.Match(uri.Query);
            if (!match.Success)
            {
                throw new StartupException("viewType.html URLs must contain exactly one query parameter, buildTypeId.");
            }

            return match.Groups[1].Value;
        }

        throw new StartupException("Build configuration URL must look like <server>/buildConfiguration/<id> or <server>/viewType.html?buildTypeId=<id>.");
    }

    /// <summary>Returns true if <paramref name="id"/> is a syntactically valid TeamCity external ID.</summary>
    /// <param name="id">Candidate ID.</param>
    /// <returns>Whether the ID is acceptable.</returns>
    public static bool IsValidId(string? id) => id is not null && IdRegex.IsMatch(id);

    /// <summary>Builds the UI URL of a build configuration.</summary>
    /// <param name="buildTypeId">Canonical ID.</param>
    /// <returns>Validated UI URL.</returns>
    public string BuildTypeUrl(string buildTypeId) => OriginString + BasePath + BuildConfigurationSegment + RequireIdRuntime(buildTypeId);

    /// <summary>Builds the UI URL of a build.</summary>
    /// <param name="buildTypeId">Canonical configuration ID.</param>
    /// <param name="buildId">Build ID.</param>
    /// <returns>Validated UI URL.</returns>
    public string BuildUrl(string buildTypeId, long buildId)
    {
        if (buildId <= 0)
        {
            throw new DiagnosticException(ErrorCode.InternalError, "Internal URL construction failed.");
        }

        return BuildTypeUrl(buildTypeId) + "/" + buildId.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Builds the UI URL of the tests tab of a build.</summary>
    /// <param name="buildTypeId">Canonical configuration ID.</param>
    /// <param name="buildId">Build ID.</param>
    /// <returns>Validated UI URL.</returns>
    public string BuildTestsUrl(string buildTypeId, long buildId) => BuildUrl(buildTypeId, buildId) + "?buildTab=tests";

    /// <summary>Checks that a URL matches the configured origin and a known TeamCity UI pattern.</summary>
    /// <param name="url">URL to check.</param>
    /// <returns>True if acceptable.</returns>
    public bool IsAllowedUiUrl(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !SameOrigin(uri))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Query) && uri.Query != "?buildTab=tests")
        {
            return false;
        }

        return _uiPathRegex.IsMatch(uri.AbsolutePath);
    }

    /// <summary>Throws if a URL is not an allowed UI URL (post-condition for every returned link).</summary>
    /// <param name="url">URL to check.</param>
    /// <returns>The same URL.</returns>
    public string EnsureUiUrl(string url)
    {
        if (!IsAllowedUiUrl(url))
        {
            throw new DiagnosticException(ErrorCode.InternalError, "A generated link failed origin validation and was withheld.");
        }

        return url;
    }

    /// <summary>Creates an origin-locked REST API URI from an internal path and query parameters.</summary>
    /// <param name="path">Internal path beginning with <c>/</c>.</param>
    /// <param name="query">Query parameters (encoded here).</param>
    /// <returns>The absolute URI.</returns>
    public Uri CreateApiUri(string path, IEnumerable<KeyValuePair<string, string>>? query)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '/' || path.Contains("..", StringComparison.Ordinal) || path.Contains('%') || path.Contains('\\'))
        {
            throw new DiagnosticException(ErrorCode.InternalError, "Internal request construction failed.");
        }

        var builder = new System.Text.StringBuilder(OriginString).Append(BasePath).Append(path);
        var first = true;
        if (query is not null)
        {
            foreach (var pair in query)
            {
                builder.Append(first ? '?' : '&')
                    .Append(Uri.EscapeDataString(pair.Key))
                    .Append('=')
                    .Append(Uri.EscapeDataString(pair.Value));
                first = false;
            }
        }

        if (!Uri.TryCreate(builder.ToString(), UriKind.Absolute, out var uri) || !SameOrigin(uri) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new DiagnosticException(ErrorCode.InternalError, "Internal request construction failed.");
        }

        return uri;
    }

    /// <summary>Compares scheme, host and effective port with the configured origin.</summary>
    /// <param name="other">URI to compare.</param>
    /// <returns>True if identical origin.</returns>
    public bool SameOrigin(Uri other) =>
        string.Equals(other.Scheme, Origin.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(other.Host, Origin.Host, StringComparison.OrdinalIgnoreCase)
        && other.Port == Origin.Port;

    private static string RequireId(string id)
    {
        if (!IdRegex.IsMatch(id))
        {
            throw new StartupException("Build configuration URL does not contain a valid buildType ID.");
        }

        return id;
    }

    private static string RequireIdRuntime(string id)
    {
        if (!IdRegex.IsMatch(id))
        {
            throw new DiagnosticException(ErrorCode.InternalError, "Internal URL construction failed.");
        }

        return id;
    }

    private static void EnsureScheme(Uri uri, bool allowInsecureHttp, string what)
    {
        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            return;
        }

#if DEBUG
        if (allowInsecureHttp && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)
        {
            return;
        }
#else
        _ = allowInsecureHttp;
#endif
        throw new StartupException($"{what} must use https.");
    }

    private static void ValidateRaw(string? value, string what, bool allowQuery)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new StartupException($"{what} is required.");
        }

        if (value.Length > 2048)
        {
            throw new StartupException($"{what} is too long.");
        }

        foreach (var c in value)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                throw new StartupException($"{what} contains whitespace or control characters.");
            }
        }

        if (value.Contains('%') || value.Contains('\\') || value.Contains('#'))
        {
            throw new StartupException($"{what} must not contain encoded characters, backslashes or fragments.");
        }

        // Dot segments must be rejected on the raw text: System.Uri collapses them while parsing, which would
        // silently change the path that was configured.
        if (value.Split('/', '?').Any(segment => segment is "." or ".."))
        {
            throw new StartupException($"{what} must not contain dot segments.");
        }

        if (!allowQuery && value.Contains('?'))
        {
            throw new StartupException($"{what} must not contain a query string.");
        }
    }
}
