using System.Text.RegularExpressions;
using Xunit;

namespace TeamCityDiagnosticMcp.SecurityTests;

/// <summary>Static guards over the production source tree (SEC-005, SEC-012, SEC-022, SEC-026).</summary>
public class SourceScanTests
{
    private static string SourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "global.json")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src");
    }

    private static IEnumerable<(string Path, string Text)> Sources() =>
        Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(p => (p, File.ReadAllText(p)));

    private static void AssertNone(string pattern)
    {
        var regex = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        var hits = Sources().Where(s => regex.IsMatch(s.Text)).Select(s => Path.GetFileName(s.Path)).ToList();
        Assert.True(hits.Count == 0, "Forbidden pattern found in: " + string.Join(", ", hits));
    }

    [Fact(DisplayName = "SEC-022: STDOUT is never written by production code")]
    public void NoStdout() => AssertNone(@"Console\s*\.\s*(Write|WriteLine|Out|OpenStandardOutput|SetOut)\b");

    [Fact(DisplayName = "SEC-005: no mutating HTTP verbs are used")]
    public void NoMutatingVerbs() => AssertNone(@"HttpMethod\s*\.\s*(Post|Put|Delete|Patch)\b|new\s+HttpMethod\s*\(");

    [Fact(DisplayName = "SEC-012: redirects and cookies are never enabled")]
    public void NoRedirectsOrCookies() => AssertNone(@"AllowAutoRedirect\s*=\s*true|UseCookies\s*=\s*true");

    [Fact(DisplayName = "SEC-026: no shell or process execution")]
    public void NoProcessExecution() => AssertNone(@"System\.Diagnostics\.Process\b|\bProcess\s*\.\s*Start\b|ProcessStartInfo");

    [Fact(DisplayName = "SEC-013: certificate validation is never disabled")]
    public void NoTlsBypass() => AssertNone(@"ServerCertificateCustomValidationCallback|DangerousAcceptAnyServerCertificateValidator|CheckCertificateRevocationList\s*=\s*false");

    [Fact(DisplayName = "SEC-007: the token is not written to any log call")]
    public void TokenNotLogged() => AssertNone(@"Log(Information|Warning|Error|Debug|Trace|Critical)\([^;]*\.Token\b");
}
