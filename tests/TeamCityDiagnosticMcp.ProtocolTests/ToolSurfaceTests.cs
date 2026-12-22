using System.Reflection;
using ModelContextProtocol.Server;
using TeamCityDiagnosticMcp.McpHost;
using Xunit;

namespace TeamCityDiagnosticMcp.ProtocolTests;

public class ToolSurfaceTests
{
    private static readonly string[] Expected =
    {
        "teamcity_list_configurations",
        "teamcity_list_builds",
        "teamcity_get_latest_build",
        "teamcity_get_build",
        "teamcity_get_build_failures",
        "teamcity_get_build_log",
        "teamcity_get_failed_tests",
        "teamcity_get_build_settings",
        "teamcity_compare_builds",
        "teamcity_get_last_successful_build"
    };

    private static IEnumerable<(MethodInfo Method, McpServerToolAttribute Attribute)> Tools() =>
        typeof(TeamCityTools).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(m => (Method: m, Attribute: m.GetCustomAttribute<McpServerToolAttribute>()))
            .Where(t => t.Attribute is not null)
            .Select(t => (t.Method, t.Attribute!));

    [Fact(DisplayName = "AC-MCP: the tool class is registered as an MCP tool type")]
    public void IsToolType() => Assert.NotNull(typeof(TeamCityTools).GetCustomAttribute<McpServerToolTypeAttribute>());

    [Fact(DisplayName = "AC-MCP: exactly the ten specified tools are exposed")]
    public void ExactlyTenTools()
    {
        var names = Tools().Select(t => t.Attribute.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(Expected.OrderBy(n => n, StringComparer.Ordinal).ToArray(), names);
    }

    [Fact(DisplayName = "AC-MCP: the advertised name list matches the attributes")]
    public void NameListMatches()
        => Assert.Equal(Expected.OrderBy(n => n, StringComparer.Ordinal), TeamCityTools.ToolNames.OrderBy(n => n, StringComparer.Ordinal));

    [Fact(DisplayName = "AC-MCP: every tool returns Task<string> and accepts a cancellation token")]
    public void Signatures()
    {
        foreach (var (method, _) in Tools())
        {
            Assert.Equal(typeof(Task<string>), method.ReturnType);
            Assert.Contains(method.GetParameters(), p => p.ParameterType == typeof(CancellationToken));
        }
    }

    [Fact(DisplayName = "AC-MCP: every tool is marked read-only")]
    public void ReadOnly()
    {
        foreach (var (_, attribute) in Tools())
        {
            Assert.True(attribute.ReadOnly, attribute.Name);
            Assert.False(attribute.Destructive, attribute.Name);
        }
    }

    [Fact(DisplayName = "AC-MCP: tool names are unique and prefixed")]
    public void UniqueNames()
    {
        var names = Tools().Select(t => t.Attribute.Name!).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        Assert.All(names, n => Assert.StartsWith("teamcity_", n, StringComparison.Ordinal));
    }
}
