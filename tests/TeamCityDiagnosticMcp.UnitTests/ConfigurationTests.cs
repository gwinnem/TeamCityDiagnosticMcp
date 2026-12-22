using TeamCityDiagnosticMcp.Core;
using Xunit;

namespace TeamCityDiagnosticMcp.UnitTests;

public class ConfigurationTests
{
    private const string Valid = """
        {
          "schemaVersion": 1,
          "TeamCity": {
            "ServerUrl": "https://tc.example.com",
            "BuildConfigurations": [
              { "Name": "Main", "Url": "https://tc.example.com/buildConfiguration/Proj_Main" },
              { "Name": "Nightly", "Url": "https://tc.example.com/viewType.html?buildTypeId=Proj_Nightly" }
            ]
          }
        }
        """;

    [Fact(DisplayName = "R-006: valid configuration loads")]
    public void Valid_Loads()
    {
        var config = ConfigurationLoader.Parse(Valid);
        Assert.Equal(2, config.BuildConfigurations.Count);
        Assert.Equal("Proj_Main", config.BuildConfigurations[0].CandidateId);
        Assert.Equal(LimitsOptions.Defaults, config.Limits);
    }

    [Fact(DisplayName = "R-006: unsupported schemaVersion is rejected")]
    public void SchemaVersion_Rejected() =>
        Assert.Throws<StartupException>(() => ConfigurationLoader.Parse(Valid.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2")));

    [Fact(DisplayName = "R-006: unknown keys are rejected")]
    public void UnknownKey_Rejected() =>
        Assert.Throws<StartupException>(() => ConfigurationLoader.Parse(Valid.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 1, \"Extra\": true")));

    [Fact(DisplayName = "SEC-007: credential-like keys are rejected")]
    public void SecretKey_Rejected()
    {
        var ex = Assert.Throws<StartupException>(() => ConfigurationLoader.Parse(Valid.Replace("\"ServerUrl\"", "\"Token\": \"abc\", \"ServerUrl\"")));
        Assert.Contains("credential", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("abc", ex.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "R-006: duplicate keys are rejected")]
    public void DuplicateKey_Rejected() =>
        Assert.Throws<StartupException>(() => ConfigurationLoader.Parse(Valid.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 1, \"schemaVersion\": 1")));

    [Fact(DisplayName = "R-003: duplicate names are rejected")]
    public void DuplicateName_Rejected() =>
        Assert.Throws<StartupException>(() => ConfigurationLoader.Parse(Valid.Replace("\"Nightly\"", "\"main\"")));

    [Fact(DisplayName = "R-003: duplicate canonical IDs are rejected")]
    public void DuplicateId_Rejected() =>
        Assert.Throws<StartupException>(() => ConfigurationLoader.Parse(Valid.Replace("Proj_Nightly", "Proj_Main")));

    [Fact(DisplayName = "R-003: empty configuration list is rejected")]
    public void Empty_Rejected() =>
        Assert.Throws<StartupException>(() => ConfigurationLoader.Parse("""{"schemaVersion":1,"TeamCity":{"ServerUrl":"https://tc.example.com","BuildConfigurations":[]}}"""));

    [Fact(DisplayName = "R-003: foreign-origin entry is rejected")]
    public void ForeignOrigin_Rejected() =>
        Assert.Throws<StartupException>(() => ConfigurationLoader.Parse(Valid.Replace("tc.example.com/buildConfiguration", "evil.example.com/buildConfiguration")));

    [Fact(DisplayName = "R-006: invalid JSON is rejected")]
    public void InvalidJson_Rejected() => Assert.Throws<StartupException>(() => ConfigurationLoader.Parse("{"));

    [Fact(DisplayName = "SEC-029: limits can be lowered")]
    public void Limits_CanBeLowered()
    {
        var json = Valid.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 1, \"Limits\": { \"PageSize\": 5, \"MaxLogLines\": 50 }");
        var config = ConfigurationLoader.Parse(json);
        Assert.Equal(5, config.Limits.PageSize);
        Assert.Equal(50, config.Limits.MaxLogLines);
    }

    [Theory(DisplayName = "SEC-029: limits above the hard maximum are rejected")]
    [InlineData("MaxLogLines", 501)]
    [InlineData("PageSize", 101)]
    [InlineData("MaxRetries", 3)]
    [InlineData("MaxCursorAgeMinutes", 16)]
    [InlineData("PageSize", 0)]
    public void Limits_AboveMax_Rejected(string key, int value)
    {
        var json = Valid.Replace("\"schemaVersion\": 1", $"\"schemaVersion\": 1, \"Limits\": {{ \"{key}\": {value} }}");
        Assert.Throws<StartupException>(() => ConfigurationLoader.Parse(json));
    }

    [Fact(DisplayName = "R-006: missing configuration file is rejected")]
    public void MissingFile_Rejected() =>
        Assert.Throws<StartupException>(() => ConfigurationLoader.LoadFile(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json")));

    [Fact(DisplayName = "SEC-007: token is read from the environment only")]
    public void Token_FromEnvironment()
    {
        var credentials = TeamCityCredentials.FromEnvironment(name => name == "TEAMCITY_TOKEN" ? "  abc123token  " : null);
        Assert.Equal("abc123token", credentials.Token);
        Assert.DoesNotContain("abc123token", credentials.ToString(), StringComparison.Ordinal);
    }

    [Theory(DisplayName = "SEC-007: missing or malformed token fails startup")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("has space inside")]
    public void Token_Invalid(string? value) =>
        Assert.Throws<StartupException>(() => TeamCityCredentials.FromEnvironment(_ => value));
}
