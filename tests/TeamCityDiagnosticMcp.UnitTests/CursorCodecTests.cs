using TeamCityDiagnosticMcp.Core;
using Xunit;

namespace TeamCityDiagnosticMcp.UnitTests;

internal sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
}

public class CursorCodecTests
{
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
    private static readonly CursorScope Scope = new("builds", "Proj_Main", 0, "default", "", "newest", 20);

    private static (HmacCursorCodec Codec, FakeClock Clock) Create(byte[]? key = null)
    {
        var clock = new FakeClock();
        return (new HmacCursorCodec(clock, LimitsOptions.Defaults, key ?? Key), clock);
    }

    [Fact(DisplayName = "SEC-047: cursor round trips")]
    public void RoundTrip()
    {
        var (codec, _) = Create();
        var state = codec.Decode(codec.Encode(Scope, 99, 40), Scope);
        Assert.Equal(new CursorState(99, 40), state);
    }

    [Fact(DisplayName = "SEC-047: tampered cursor is rejected")]
    public void Tampered()
    {
        var (codec, _) = Create();
        var token = codec.Encode(Scope, 99, 40);
        var tampered = (token[0] == 'A' ? 'B' : 'A') + token[1..];
        var ex = Assert.Throws<DiagnosticException>(() => codec.Decode(tampered, Scope));
        Assert.Equal(ErrorCode.InvalidInput, ex.Code);
    }

    [Theory(DisplayName = "SEC-047: malformed cursors are rejected")]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("a.b.c")]
    [InlineData("!!!.???")]
    public void Malformed(string token)
    {
        var (codec, _) = Create();
        Assert.Throws<DiagnosticException>(() => codec.Decode(token, Scope));
    }

    [Fact(DisplayName = "SEC-047: oversized cursor is rejected")]
    public void Oversized()
    {
        var (codec, _) = Create();
        Assert.Throws<DiagnosticException>(() => codec.Decode(new string('a', 3000), Scope));
    }

    [Fact(DisplayName = "SEC-047: cursor is bound to its scope")]
    public void WrongScope()
    {
        var (codec, _) = Create();
        var token = codec.Encode(Scope, 99, 40);
        Assert.Throws<DiagnosticException>(() => codec.Decode(token, Scope with { ConfigurationId = "Other" }));
        Assert.Throws<DiagnosticException>(() => codec.Decode(token, Scope with { PageSize = 21 }));
        Assert.Throws<DiagnosticException>(() => codec.Decode(token, Scope with { BranchKey = "all" }));
    }

    [Fact(DisplayName = "SEC-047: cursor signed with another key is rejected")]
    public void WrongKey()
    {
        var (codec, _) = Create();
        var (other, _) = Create(Enumerable.Range(50, 32).Select(i => (byte)i).ToArray());
        Assert.Throws<DiagnosticException>(() => other.Decode(codec.Encode(Scope, 1, 0), Scope));
    }

    [Fact(DisplayName = "SEC-047: cursor expires")]
    public void Expires()
    {
        var (codec, clock) = Create();
        var token = codec.Encode(Scope, 1, 0);
        clock.UtcNow += TimeSpan.FromMinutes(14);
        codec.Decode(token, Scope);
        clock.UtcNow += TimeSpan.FromMinutes(2);
        Assert.Throws<DiagnosticException>(() => codec.Decode(token, Scope));
    }

    [Fact(DisplayName = "SEC-047: cursor from the future is rejected")]
    public void FromFuture()
    {
        var (codec, clock) = Create();
        var token = codec.Encode(Scope, 1, 0);
        clock.UtcNow -= TimeSpan.FromMinutes(5);
        Assert.Throws<DiagnosticException>(() => codec.Decode(token, Scope));
    }

    [Fact(DisplayName = "SEC-047: short key is rejected")]
    public void ShortKey() => Assert.Throws<ArgumentException>(() => new HmacCursorCodec(new FakeClock(), LimitsOptions.Defaults, new byte[4]));

    [Fact(DisplayName = "SEC-047: cursors from the random-key constructor round trip within one process")]
    public void RandomKey()
    {
        var codec = new HmacCursorCodec(new FakeClock(), LimitsOptions.Defaults);
        Assert.Equal(7, codec.Decode(codec.Encode(Scope, 7, 1), Scope).UpperBound);
    }
}
