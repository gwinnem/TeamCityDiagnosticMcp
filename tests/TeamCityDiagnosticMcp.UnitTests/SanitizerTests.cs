using System.Text.Json.Nodes;
using TeamCityDiagnosticMcp.Core;
using Xunit;

namespace TeamCityDiagnosticMcp.UnitTests;

public class SanitizerTests
{
    private const string Token = "tcTok3n-SECRET-value-1234";
    private static readonly LogSanitizer Sanitizer = new(new[] { Token });

    [Fact(DisplayName = "SEC-018: configured token is redacted wherever it appears")]
    public void Token_Redacted()
    {
        var text = Sanitizer.SanitizeText($"calling with {Token} and again {Token}");
        Assert.DoesNotContain(Token, text, StringComparison.Ordinal);
        Assert.Contains(LogSanitizer.Redacted, text, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "SEC-018: short literals are ignored")]
    public void ShortLiteral_Ignored()
        => Assert.Equal("abc", new LogSanitizer(new[] { "abc" }).SanitizeText("abc"));

    [Theory(DisplayName = "SEC-018: known secret patterns are redacted")]
    [InlineData("Authorization: Bearer abcdefghijklmnop", "abcdefghijklmnop")]
    [InlineData("password=hunter2hunter2", "hunter2hunter2")]
    [InlineData("\"apiKey\": \"supersecretvalue\"", "supersecretvalue")]
    [InlineData("jwt eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abcdefghijk", "eyJhbGciOiJIUzI1NiJ9")]
    [InlineData("clone https://user:pa55word@git.example.com/repo.git", "pa55word")]
    [InlineData("token ghp_abcdefghijklmnopqrstuvwxyz0123456789", "ghp_abcdefghijklmnopqrstuvwxyz0123456789")]
    [InlineData("key AKIAABCDEFGHIJKLMNOP end", "AKIAABCDEFGHIJKLMNOP")]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----\nMIIBOgIBAAJBAK\n-----END RSA PRIVATE KEY-----", "MIIBOgIBAAJBAK")]
    [InlineData("credentialsJSON:0123abcd-4567", "0123abcd-4567")]
    public void Patterns_Redacted(string input, string secret)
    {
        var output = Sanitizer.SanitizeText(input);
        Assert.DoesNotContain(secret, output, StringComparison.Ordinal);
        Assert.Contains(LogSanitizer.Redacted, output, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "SEC-009: ANSI sequences and control characters are stripped")]
    public void Ansi_And_Control_Stripped()
    {
        Assert.Equal("red", Sanitizer.SanitizeText("\u001b[31mred\u001b[0m"));
        Assert.Equal("ab", Sanitizer.SanitizeText("a\u0000b"));
        Assert.Equal("a\tb\n", Sanitizer.SanitizeText("a\tb\n"));
        Assert.Equal("title", Sanitizer.SanitizeText("\u001b]0;evil\u0007title"));
    }

    [Fact(DisplayName = "SEC-010: malformed UTF-16 is repaired")]
    public void LoneSurrogate_Repaired()
    {
        Assert.Equal("a\uFFFDb", Sanitizer.SanitizeText("a\uD800b"));
        Assert.Equal("a\uFFFDb", Sanitizer.SanitizeText("a\uDC00b"));
        Assert.Equal("a\U0001F600b", Sanitizer.SanitizeText("a\U0001F600b"));
    }

    [Fact(DisplayName = "SEC-030: lines are bounded before sanitizing")]
    public void Line_Truncated()
    {
        var text = Sanitizer.SanitizeLine(new string('x', 100), 10, out var truncated);
        Assert.True(truncated);
        Assert.Equal(10, text.Length);
        Sanitizer.SanitizeLine("short", 10, out var notTruncated);
        Assert.False(notTruncated);
    }

    [Fact(DisplayName = "SEC-018: null and empty input give empty output")]
    public void NullEmpty()
    {
        Assert.Equal(string.Empty, Sanitizer.SanitizeText(null));
        Assert.Equal(string.Empty, Sanitizer.SanitizeText(string.Empty));
        Assert.Equal(string.Empty, Sanitizer.SanitizeLine(null, 5, out _));
    }

    [Fact(DisplayName = "SEC-020: result sanitizer walks every string and skips server-generated fields")]
    public void ResultSanitizer_Walks()
    {
        var node = JsonNode.Parse($$"""
            {
              "schemaVersion": "1",
              "correlationId": "token=keepkeepkeep",
              "data": { "message": "password=topsecretvalue", "items": ["Bearer abcdefghijklmnop", { "x": "{{Token}}" }] },
              "completeness": { "nextCursor": "token=keepme" }
            }
            """);
        new ResultSanitizer(Sanitizer).Sanitize(node);
        var text = node!.ToJsonString();
        Assert.DoesNotContain("topsecretvalue", text, StringComparison.Ordinal);
        Assert.DoesNotContain("abcdefghijklmnop", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, text, StringComparison.Ordinal);
        Assert.Contains("token=keepkeepkeep", text, StringComparison.Ordinal);
        Assert.Contains("token=keepme", text, StringComparison.Ordinal);
    }
}
