using TeamCityDiagnosticMcp.Core;
using TeamCityDiagnosticMcp.TeamCity;
using Xunit;

namespace TeamCityDiagnosticMcp.SecurityTests;

public class EndpointAndSecretTests
{
    [Theory(DisplayName = "SEC-014: allowlisted endpoints pass")]
    [InlineData("/app/rest/server")]
    [InlineData("/app/rest/builds")]
    [InlineData("/app/rest/builds/id:123")]
    [InlineData("/app/rest/buildTypes/id:Proj_Main")]
    [InlineData("/app/rest/problemOccurrences")]
    [InlineData("/app/rest/testOccurrences")]
    [InlineData("/app/rest/agents")]
    [InlineData("/downloadBuildLog.html")]
    public void Allowed(string path) => EndpointPolicy.EnsureAllowed(path);

    [Theory(DisplayName = "SEC-014: mutation, artifact, VCS and discovery endpoints are refused")]
    [InlineData("/app/rest/buildQueue")]
    [InlineData("/app/rest/builds/id:1/artifacts/content/x")]
    [InlineData("/app/rest/builds/id:1/cancelRequest")]
    [InlineData("/app/rest/vcs-roots")]
    [InlineData("/app/rest/users")]
    [InlineData("/app/rest/projects")]
    [InlineData("/app/rest/buildTypes")]
    [InlineData("/app/rest/builds/id:abc")]
    [InlineData("/admin/admin.html")]
    [InlineData("/app/rest/server/../users")]
    [InlineData("https://evil.example.com/app/rest/server")]
    [InlineData("")]
    public void Refused(string path) => Assert.ThrowsAny<Exception>(() => EndpointPolicy.EnsureAllowed(path));

    [Fact(DisplayName = "SEC-014: endpoint helper paths are themselves allowed")]
    public void HelpersAllowed()
    {
        EndpointPolicy.EnsureAllowed(EndpointPolicy.Build(5));
        EndpointPolicy.EnsureAllowed(EndpointPolicy.BuildType("Proj_Main"));
    }

    [Fact(DisplayName = "SEC-007: credentials never reveal the token through ToString")]
    public void TokenNotInToString()
        => Assert.DoesNotContain("tok-123456", new TeamCityCredentials("tok-123456").ToString(), StringComparison.Ordinal);

    [Fact(DisplayName = "SEC-007: the configuration loader refuses embedded tokens")]
    public void ConfigRefusesToken()
    {
        const string json = """{"schemaVersion":1,"TeamCity":{"ServerUrl":"https://tc.example.com","BuildConfigurations":[{"Name":"a","Url":"https://tc.example.com/buildConfiguration/A","ApiToken":"x"}]}}""";
        Assert.Throws<StartupException>(() => ConfigurationLoader.Parse(json));
    }

    [Fact(DisplayName = "SEC-016: the log filter is a literal, not a regular expression")]
    public void FilterIsLiteral()
    {
        var selector = new FilterStepSelector("(a+)+$", null);
        Assert.True(selector.Accept("matches (a+)+$ literally"));
        Assert.False(selector.Accept("aaaaaaaaaaaaaaaaaaaaaaaa!"));
    }

    [Fact(DisplayName = "SEC-016: the log filter is case-insensitive and honours the step index")]
    public void FilterAndStep()
    {
        var selector = new FilterStepSelector("ERROR", 2);
        Assert.False(selector.Accept("[Step 1/3] an error here"));
        Assert.True(selector.Accept("[Step 2/3] another Error here"));
        Assert.False(selector.Accept("[Step 2/3] fine"));
        Assert.Equal(2, selector.CurrentStepIndex);
    }
}
