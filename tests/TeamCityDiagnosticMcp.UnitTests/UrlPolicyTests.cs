using TeamCityDiagnosticMcp.Core;
using Xunit;

namespace TeamCityDiagnosticMcp.UnitTests;

public class UrlPolicyTests
{
    private static TeamCityUrlPolicy Policy(string url = "https://tc.example.com") => TeamCityUrlPolicy.Create(url);

    [Fact(DisplayName = "SEC-012: origin string is scheme and authority only")]
    public void Origin_IsAuthorityOnly()
    {
        var policy = Policy("https://tc.example.com/");
        Assert.Equal("https://tc.example.com", policy.OriginString);
        Assert.Equal(string.Empty, policy.BasePath);
    }

    [Theory(DisplayName = "SEC-013: invalid server URLs are rejected")]
    [InlineData("http://tc.example.com")]
    [InlineData("https://user:pw@tc.example.com")]
    [InlineData("https://tc.example.com?x=1")]
    [InlineData("https://tc.example.com/#frag")]
    [InlineData("https://tc.example.com/%2e%2e/x")]
    [InlineData("https://tc.example.com/a/../b")]
    [InlineData("ftp://tc.example.com")]
    [InlineData("not a url")]
    [InlineData("")]
    public void Create_RejectsInvalid(string url) => Assert.Throws<StartupException>(() => TeamCityUrlPolicy.Create(url));

    [Fact(DisplayName = "SEC-015: base path is kept and used for URLs")]
    public void BasePath_IsUsed()
    {
        var policy = Policy("https://tc.example.com/teamcity");
        Assert.Equal("/teamcity", policy.BasePath);
        Assert.Equal("https://tc.example.com/teamcity/buildConfiguration/Proj_Build", policy.BuildTypeUrl("Proj_Build"));
    }

    [Theory(DisplayName = "R-003: configuration URLs resolve to a candidate ID")]
    [InlineData("https://tc.example.com/buildConfiguration/Proj_Build", "Proj_Build")]
    [InlineData("https://tc.example.com/buildConfiguration/Proj_Build/", "Proj_Build")]
    [InlineData("https://tc.example.com/viewType.html?buildTypeId=Proj_Build", "Proj_Build")]
    public void ParseConfigurationUrl_Valid(string url, string expected)
        => Assert.Equal(expected, Policy().ParseConfigurationUrl(url));

    [Theory(DisplayName = "SEC-012: foreign or malformed configuration URLs are rejected")]
    [InlineData("https://other.example.com/buildConfiguration/Proj_Build")]
    [InlineData("https://tc.example.com:8443/buildConfiguration/Proj_Build")]
    [InlineData("https://tc.example.com/buildConfiguration/Proj_Build?x=1")]
    [InlineData("https://tc.example.com/viewType.html?buildTypeId=A&other=1")]
    [InlineData("https://tc.example.com/viewType.html")]
    [InlineData("https://tc.example.com/overview.html")]
    [InlineData("https://tc.example.com/buildConfiguration/1bad")]
    [InlineData("https://tc.example.com/buildConfiguration/a%2fb")]
    [InlineData("https://tc.example.com/buildConfiguration/a b")]
    public void ParseConfigurationUrl_Invalid(string url)
        => Assert.Throws<StartupException>(() => Policy().ParseConfigurationUrl(url));

    [Fact(DisplayName = "SEC-015: URL outside the base path is rejected")]
    public void ParseConfigurationUrl_OutsideBasePath()
        => Assert.Throws<StartupException>(() => Policy("https://tc.example.com/teamcity").ParseConfigurationUrl("https://tc.example.com/buildConfiguration/A"));

    [Theory(DisplayName = "SEC-017: only known UI URL shapes are allowed")]
    [InlineData("https://tc.example.com/buildConfiguration/Proj_Build", true)]
    [InlineData("https://tc.example.com/buildConfiguration/Proj_Build/123", true)]
    [InlineData("https://tc.example.com/buildConfiguration/Proj_Build/123?buildTab=tests", true)]
    [InlineData("https://tc.example.com/viewLog.html", true)]
    [InlineData("https://evil.example.com/buildConfiguration/Proj_Build", false)]
    [InlineData("https://tc.example.com/admin/editBuildType.html", false)]
    [InlineData("https://tc.example.com/buildConfiguration/Proj_Build/123?x=1", false)]
    [InlineData("https://tc.example.com/buildConfiguration/Proj_Build#a", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsAllowedUiUrl(string? url, bool expected) => Assert.Equal(expected, Policy().IsAllowedUiUrl(url));

    [Fact(DisplayName = "SEC-017: generated build URLs pass validation")]
    public void GeneratedUrls_AreValid()
    {
        var policy = Policy();
        Assert.True(policy.IsAllowedUiUrl(policy.BuildUrl("Proj_Build", 42)));
        Assert.True(policy.IsAllowedUiUrl(policy.BuildTestsUrl("Proj_Build", 42)));
        Assert.Throws<DiagnosticException>(() => policy.BuildUrl("Proj_Build", 0));
        Assert.Throws<DiagnosticException>(() => policy.BuildTypeUrl("bad id"));
        Assert.Throws<DiagnosticException>(() => policy.EnsureUiUrl("https://evil.example.com/x"));
    }

    [Fact(DisplayName = "SEC-014: API URIs are origin locked and encode query values")]
    public void CreateApiUri_EncodesAndLocks()
    {
        var uri = Policy().CreateApiUri("/app/rest/builds", new[] { new KeyValuePair<string, string>("locator", "buildType:X,count:1") });
        Assert.StartsWith("https://tc.example.com/app/rest/builds?locator=", uri.AbsoluteUri);
        Assert.DoesNotContain("buildType:X,count:1", uri.AbsoluteUri);
    }

    [Theory(DisplayName = "SEC-014: unsafe internal API paths are rejected")]
    [InlineData("app/rest/builds")]
    [InlineData("/app/../etc")]
    [InlineData("/app/%2e")]
    [InlineData("")]
    public void CreateApiUri_RejectsUnsafePaths(string path)
        => Assert.Throws<DiagnosticException>(() => Policy().CreateApiUri(path, null));

    [Theory(DisplayName = "R-003: build type ID syntax")]
    [InlineData("Proj_Build", true)]
    [InlineData("a", true)]
    [InlineData("1abc", false)]
    [InlineData("a-b", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidId(string? id, bool expected) => Assert.Equal(expected, TeamCityUrlPolicy.IsValidId(id));
}
