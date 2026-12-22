using System.Text.RegularExpressions;
using TeamCityDiagnosticMcp.Core;

namespace TeamCityDiagnosticMcp.TeamCity;

/// <summary>
/// Explicit internal allowlist of read-only endpoints (spec section 3, SEC-005). Only GET is ever issued and
/// only these paths may be requested; anything else is an internal error. The mapping must be verified against
/// the installed TeamCity version (spec section 20) - see docs/endpoint-mapping.md.
/// </summary>
public static class EndpointPolicy
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    private static readonly Regex[] Allowed =
    {
        new(@"^/app/rest/server$", RegexOptions.CultureInvariant, Timeout),
        new(@"^/app/rest/buildTypes/id:[A-Za-z][A-Za-z0-9_]{0,199}$", RegexOptions.CultureInvariant, Timeout),
        new(@"^/app/rest/builds$", RegexOptions.CultureInvariant, Timeout),
        new(@"^/app/rest/builds/id:[1-9][0-9]{0,18}$", RegexOptions.CultureInvariant, Timeout),
        new(@"^/app/rest/problemOccurrences$", RegexOptions.CultureInvariant, Timeout),
        new(@"^/app/rest/testOccurrences$", RegexOptions.CultureInvariant, Timeout),
        new(@"^/app/rest/agents$", RegexOptions.CultureInvariant, Timeout),
        new(@"^/downloadBuildLog\.html$", RegexOptions.CultureInvariant, Timeout)
    };

    /// <summary>Server information endpoint.</summary>
    public const string Server = "/app/rest/server";

    /// <summary>Build list endpoint.</summary>
    public const string Builds = "/app/rest/builds";

    /// <summary>Problem occurrences endpoint.</summary>
    public const string ProblemOccurrences = "/app/rest/problemOccurrences";

    /// <summary>Test occurrences endpoint.</summary>
    public const string TestOccurrences = "/app/rest/testOccurrences";

    /// <summary>Agents endpoint.</summary>
    public const string Agents = "/app/rest/agents";

    /// <summary>Build log download endpoint (non-REST; verify per installation).</summary>
    public const string BuildLog = "/downloadBuildLog.html";

    /// <summary>Path of one build type.</summary>
    /// <param name="id">Canonical ID.</param>
    /// <returns>The path.</returns>
    public static string BuildType(string id) => "/app/rest/buildTypes/id:" + id;

    /// <summary>Path of one build.</summary>
    /// <param name="id">Build ID.</param>
    /// <returns>The path.</returns>
    public static string Build(long id) => "/app/rest/builds/id:" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Throws if the path is not an allowlisted endpoint.</summary>
    /// <param name="path">Internal request path.</param>
    /// <exception cref="DiagnosticException">INTERNAL_ERROR for a non-allowlisted path.</exception>
    public static void EnsureAllowed(string path)
    {
        if (path is null || !Allowed.Any(r => r.IsMatch(path)))
        {
            throw new DiagnosticException(ErrorCode.InternalError, "An internal request was blocked by the endpoint allowlist.");
        }
    }
}
