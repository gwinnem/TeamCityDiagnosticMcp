using TeamCityDiagnosticMcp.Core;
using TeamCityDiagnosticMcp.Diagnostics;
using Xunit;

namespace TeamCityDiagnosticMcp.UnitTests;

public class LogParserTests
{
    private static readonly LogSanitizer Sanitizer = new();

    private static List<LogLine> Lines(params string[] text) =>
        text.Select((t, i) => new LogLine(i + 1, t, false, null, null)).ToList();

    [Fact(DisplayName = "AC-DIAG: compiler diagnostics are extracted with file, line and code")]
    public void Compiler()
    {
        var result = LogParser.Parse(Lines(@"src\A.cs(10,5): error CS1002: ; expected [C:\w\A.csproj]"), Sanitizer);
        var observation = Assert.Single(result);
        Assert.Equal(FailureCategory.Compilation, observation.Category);
        Assert.Equal("CS1002", observation.ErrorCode);
        Assert.Equal(10, observation.Line);
        Assert.Equal(5, observation.Column);
        Assert.Equal(ObservationConfidence.Parsed, observation.Confidence);
    }

    [Fact(DisplayName = "AC-DIAG: warnings are not reported as failures")]
    public void Warnings_Ignored()
    {
        var result = LogParser.Parse(Lines(@"src\A.cs(10,5): warning CS0168: unused variable"), Sanitizer);
        Assert.DoesNotContain(result, o => o.ErrorCode == "CS0168");
    }

    [Fact(DisplayName = "AC-DIAG: duplicate lines produce one observation")]
    public void Duplicates()
    {
        var line = @"src\A.cs(10,5): error CS1002: ; expected";
        Assert.Single(LogParser.Parse(Lines(line, line), Sanitizer));
    }

    [Fact(DisplayName = "AC-DIAG: empty log yields no observations")]
    public void Empty() => Assert.Empty(LogParser.Parse(Array.Empty<LogLine>(), Sanitizer));

    [Fact(DisplayName = "SEC-009: observation text is sanitized")]
    public void Sanitized()
    {
        var result = LogParser.Parse(Lines(@"src\A.cs(1,1): error CS0001: password=topsecretvalue leaked"), Sanitizer);
        Assert.All(result, o => Assert.DoesNotContain("topsecretvalue", o.Message + o.OriginalSanitizedExcerpt, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "AC-DIAG: test details split into message and stack trace")]
    public void SplitDetails()
    {
        var (message, stack) = LogParser.SplitTestDetails("Assert.Equal failed\nExpected: 1\n   at My.Tests.Foo() in C:\\w\\FooTests.cs:line 42\n   at Other()");
        Assert.Equal("Assert.Equal failed\nExpected: 1", message);
        Assert.StartsWith("at My.Tests.Foo()", stack, StringComparison.Ordinal);
        Assert.Equal((string.Empty, string.Empty), LogParser.SplitTestDetails("  "));
        Assert.Equal(("plain message", string.Empty), LogParser.SplitTestDetails("plain message"));
    }

    [Fact(DisplayName = "AC-DIAG: first stack frame location is extracted")]
    public void Location()
    {
        var (file, line) = LogParser.FirstLocation("at A.B() in C:\\w\\FooTests.cs:line 42");
        Assert.Equal("C:\\w\\FooTests.cs", file);
        Assert.Equal(42, line);
        Assert.Equal((null, null), LogParser.FirstLocation("at A.B()"));
        Assert.Equal((null, null), LogParser.FirstLocation(null));
    }

    [Theory(DisplayName = "AC-DIAG: TeamCity service message escapes are decoded")]
    [InlineData("a|nb", "a\nb")]
    [InlineData("a|'b", "a'b")]
    [InlineData("a||b", "a|b")]
    [InlineData("a|[b|]", "a[b]")]
    [InlineData("|0x0041", "A")]
    [InlineData("trailing|", "trailing|")]
    public void Unescape(string input, string expected) => Assert.Equal(expected, LogParser.Unescape(input));
}
