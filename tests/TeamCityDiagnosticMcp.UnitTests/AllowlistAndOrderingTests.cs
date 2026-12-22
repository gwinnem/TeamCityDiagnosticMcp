using TeamCityDiagnosticMcp.Core;
using Xunit;

namespace TeamCityDiagnosticMcp.UnitTests;

public class AllowlistAndOrderingTests
{
    private static AllowedConfiguration Config(string alias, string id) => new(alias, id, "https://tc.example.com/buildConfiguration/" + id);

    [Fact(DisplayName = "R-003: allowlist lookups are case-insensitive")]
    public void Lookups()
    {
        var list = new Allowlist(new[] { Config("Main", "Proj_Main"), Config("Nightly", "Proj_Nightly") });
        Assert.True(list.TryGetByAlias("main", out var byAlias));
        Assert.Equal("Proj_Main", byAlias.CanonicalId);
        Assert.True(list.TryGetById("PROJ_NIGHTLY", out var byId));
        Assert.Equal("Nightly", byId.Alias);
        Assert.False(list.TryGetById("Proj_Other", out _));
        Assert.Equal(2, list.All.Count);
    }

    [Fact(DisplayName = "R-003: empty or duplicate allowlists are rejected")]
    public void Invalid()
    {
        Assert.Throws<StartupException>(() => new Allowlist(Array.Empty<AllowedConfiguration>()));
        Assert.Throws<StartupException>(() => new Allowlist(new[] { Config("A", "X1"), Config("a", "X2") }));
        Assert.Throws<StartupException>(() => new Allowlist(new[] { Config("A", "X1"), Config("B", "x1") }));
    }

    [Fact(DisplayName = "R-006: allowlist reads fail closed before activation")]
    public void Holder_FailsClosed()
    {
        var holder = new AllowlistHolder();
        var ex = Assert.Throws<DiagnosticException>(() => holder.Current);
        Assert.Equal(ErrorCode.InternalError, ex.Code);
        holder.Activate(new Allowlist(new[] { Config("A", "X1") }));
        Assert.Single(holder.Current.All);
        Assert.Throws<InvalidOperationException>(() => holder.Activate(new Allowlist(new[] { Config("B", "X2") })));
    }

    [Fact(DisplayName = "R-006: capabilities default to unsupported")]
    public void Capabilities_Default()
    {
        var holder = new CapabilityHolder();
        Assert.False(holder.Current.TestOccurrences);
        holder.Set(new ServerCapabilities("2025.11", true, true, false));
        Assert.True(holder.Current.TestOccurrences);
    }

    private static BuildSummary Build(long id, DateTimeOffset? queued) =>
        new(id, id.ToString(), "Proj_Main", "finished", "SUCCESS", null, null, true, false, null, false, false, queued, null, null);

    [Fact(DisplayName = "AC-FUNC: builds are ordered by queue time then build ID, newest first")]
    public void Ordering()
    {
        var t = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var ordered = BuildOrdering.NewestFirst(new[]
        {
            Build(1, t), Build(5, t.AddHours(1)), Build(3, t), Build(9, null), Build(4, t.AddHours(1))
        });
        Assert.Equal(new long[] { 5, 4, 3, 1, 9 }, ordered.Select(b => b.Id).ToArray());
    }

    [Fact(DisplayName = "SEC-047: branch selector keys are distinct")]
    public void BranchKeys()
    {
        Assert.Equal("default", BranchSelector.DefaultBranch.Key);
        Assert.Equal("all", BranchSelector.AllBranches.Key);
        Assert.Equal("n:main", BranchSelector.Named("main").Key);
    }

    [Theory(DisplayName = "SEC-021: error codes map to stable wire strings")]
    [InlineData(ErrorCode.InvalidInput, "INVALID_INPUT")]
    [InlineData(ErrorCode.NotFound, "NOT_FOUND")]
    [InlineData(ErrorCode.Unauthenticated, "UNAUTHENTICATED")]
    [InlineData(ErrorCode.Forbidden, "FORBIDDEN")]
    [InlineData(ErrorCode.UpstreamUnavailable, "UPSTREAM_UNAVAILABLE")]
    [InlineData(ErrorCode.Timeout, "TIMEOUT")]
    [InlineData(ErrorCode.LimitExceeded, "LIMIT_EXCEEDED")]
    [InlineData(ErrorCode.UnsupportedCapability, "UNSUPPORTED_CAPABILITY")]
    [InlineData(ErrorCode.InternalError, "INTERNAL_ERROR")]
    public void ErrorWire(ErrorCode code, string wire) => Assert.Equal(wire, code.ToWire());

    [Fact(DisplayName = "SEC-043: NOT_FOUND message is neutral")]
    public void NeutralNotFound()
    {
        var ex = DiagnosticException.NotFound();
        Assert.Equal(ErrorCode.NotFound, ex.Code);
        Assert.Equal(DiagnosticException.NeutralNotFoundMessage, ex.Message);
    }

    [Fact(DisplayName = "AC-API: input validation bounds")]
    public void InputValidation()
    {
        Assert.Throws<DiagnosticException>(() => InputValidator.RequireAlias(null));
        Assert.Throws<DiagnosticException>(() => InputValidator.RequireAlias("bad\nalias"));
        Assert.Throws<DiagnosticException>(() => InputValidator.RequireId(0, "buildId"));
        Assert.Equal(7, InputValidator.RequireId(7, "buildId"));
        Assert.Equal(20, InputValidator.PageSize(null, 20));
        Assert.Throws<DiagnosticException>(() => InputValidator.PageSize(101, 20));
        Assert.Throws<DiagnosticException>(() => InputValidator.MaxLines(501, 500));
        Assert.Throws<DiagnosticException>(() => InputValidator.OptionalBranch("a(b)"));
        Assert.Throws<DiagnosticException>(() => InputValidator.ResolveBranch("main", true));
        Assert.Equal(BranchSelector.AllBranches, InputValidator.ResolveBranch(null, true));
        Assert.Equal(BranchSelector.DefaultBranch, InputValidator.ResolveBranch(null, null));
        Assert.Equal("n:release/1.0", InputValidator.ResolveBranch("release/1.0", null).Key);
    }
}
