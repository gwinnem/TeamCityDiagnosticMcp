using Microsoft.Extensions.Logging.Abstractions;
using TeamCityDiagnosticMcp.Core;
using Xunit;

namespace TeamCityDiagnosticMcp.SecurityTests;

/// <summary>Gateway fake that only supports the minimal ownership lookup.</summary>
internal sealed class OwnershipGateway : ITeamCityGateway
{
    public Dictionary<long, BuildOwnership?> Builds { get; } = new();
    public Exception? Throw { get; set; }
    public int OwnershipCalls { get; private set; }

    public Task<BuildOwnership?> GetBuildOwnershipAsync(long buildId, CancellationToken cancellationToken)
    {
        OwnershipCalls++;
        if (Throw is not null)
        {
            throw Throw;
        }

        return Task.FromResult(Builds.TryGetValue(buildId, out var o) ? o : null);
    }

    public Task<string> GetServerVersionAsync(CancellationToken c) => throw new NotSupportedException();
    public Task<ResolvedBuildType> GetBuildTypeAsync(string id, CancellationToken c) => throw new NotSupportedException();
    public Task<bool> ProbeCapabilityAsync(OptionalCapability k, string id, CancellationToken c) => throw new NotSupportedException();
    public Task<IReadOnlyList<BuildSummary>> ListBuildsAsync(BuildListQuery q, CancellationToken c) => throw new NotSupportedException();
    public Task<BuildDetails?> GetBuildDetailsAsync(long id, bool p, CancellationToken c) => throw new NotSupportedException();
    public Task<IReadOnlyList<BuildProblem>> GetBuildProblemsAsync(long id, int n, CancellationToken c) => throw new NotSupportedException();
    public Task<IReadOnlyList<TestOccurrence>> GetFailedTestsAsync(long id, int s, int n, CancellationToken c) => throw new NotSupportedException();
    public Task<LogResult> ReadBuildLogAsync(long id, LogRequest r, CancellationToken c) => throw new NotSupportedException();
    public Task<RawBuildTypeSettings> GetBuildTypeSettingsAsync(string id, CancellationToken c) => throw new NotSupportedException();
    public Task<IReadOnlyList<string>> GetCompatibleAgentNamesAsync(string id, int n, CancellationToken c) => throw new NotSupportedException();
}

public class AuthorizationTests
{
    private static (BuildAuthorizationService Service, OwnershipGateway Gateway) Create()
    {
        var holder = new AllowlistHolder();
        holder.Activate(new Allowlist(new[]
        {
            new AllowedConfiguration("Main", "Proj_Main", "https://tc.example.com/buildConfiguration/Proj_Main")
        }));
        var gateway = new OwnershipGateway();
        gateway.Builds[1] = new BuildOwnership(1, "Proj_Main", "main");
        gateway.Builds[2] = new BuildOwnership(2, "Other_Foreign", "main");
        gateway.Builds[3] = new BuildOwnership(99, "Proj_Main", null);
        return (new BuildAuthorizationService(holder, gateway, NullLogger<BuildAuthorizationService>.Instance), gateway);
    }

    [Fact(DisplayName = "SEC-001: an allowlisted build is authorized")]
    public async Task Allowed()
    {
        var (service, _) = Create();
        var build = await service.AuthorizeBuildAsync(1, default);
        Assert.Equal("Proj_Main", build.Config.CanonicalId);
    }

    [Fact(DisplayName = "SEC-043: missing, foreign and mismatched builds are indistinguishable")]
    public async Task Indistinguishable()
    {
        var (service, gateway) = Create();
        var errors = new List<DiagnosticException>();
        foreach (var id in new long[] { 404, 2, 3 })
        {
            errors.Add(await Assert.ThrowsAsync<DiagnosticException>(() => service.AuthorizeBuildAsync(id, default)));
        }

        gateway.Throw = new DiagnosticException(ErrorCode.Forbidden, "denied");
        errors.Add(await Assert.ThrowsAsync<DiagnosticException>(() => service.AuthorizeBuildAsync(1, default)));
        gateway.Throw = new DiagnosticException(ErrorCode.NotFound, DiagnosticException.NeutralNotFoundMessage);
        errors.Add(await Assert.ThrowsAsync<DiagnosticException>(() => service.AuthorizeBuildAsync(1, default)));

        Assert.All(errors, e =>
        {
            Assert.Equal(ErrorCode.NotFound, e.Code);
            Assert.Equal(DiagnosticException.NeutralNotFoundMessage, e.Message);
        });
    }

    [Fact(DisplayName = "SEC-043: foreign build type IDs never appear in errors")]
    public async Task ForeignIdNotLeaked()
    {
        var (service, _) = Create();
        var ex = await Assert.ThrowsAsync<DiagnosticException>(() => service.AuthorizeBuildAsync(2, default));
        Assert.DoesNotContain("Other_Foreign", ex.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "SEC-001: upstream failures other than not-found/forbidden are not swallowed")]
    public async Task UpstreamFailurePropagates()
    {
        var (service, gateway) = Create();
        gateway.Throw = new DiagnosticException(ErrorCode.UpstreamUnavailable, "down");
        var ex = await Assert.ThrowsAsync<DiagnosticException>(() => service.AuthorizeBuildAsync(1, default));
        Assert.Equal(ErrorCode.UpstreamUnavailable, ex.Code);
    }

    [Theory(DisplayName = "SEC-003: invalid build IDs are rejected before any upstream call")]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task InvalidIds(long id)
    {
        var (service, gateway) = Create();
        var ex = await Assert.ThrowsAsync<DiagnosticException>(() => service.AuthorizeBuildAsync(id, default));
        Assert.Equal(ErrorCode.InvalidInput, ex.Code);
        Assert.Equal(0, gateway.OwnershipCalls);
    }

    [Fact(DisplayName = "SEC-001: unknown alias is a neutral NOT_FOUND")]
    public void UnknownAlias()
    {
        var (service, _) = Create();
        Assert.Equal("Proj_Main", service.ResolveAlias("main").CanonicalId);
        var ex = Assert.Throws<DiagnosticException>(() => service.ResolveAlias("nope"));
        Assert.Equal(ErrorCode.NotFound, ex.Code);
    }

    [Fact(DisplayName = "SEC-049: response ownership is revalidated")]
    public void EnsureOwned()
    {
        var (service, _) = Create();
        var config = service.ResolveAlias("Main");
        service.EnsureOwned(config, "proj_main");
        Assert.Throws<DiagnosticException>(() => service.EnsureOwned(config, "Other_Foreign"));
        Assert.Throws<DiagnosticException>(() => service.EnsureOwned(config, null));
    }

    [Fact(DisplayName = "SEC-001: no allowlist activation means no authorization")]
    public async Task FailsClosedBeforeActivation()
    {
        var service = new BuildAuthorizationService(new AllowlistHolder(), new OwnershipGateway(), NullLogger<BuildAuthorizationService>.Instance);
        await Assert.ThrowsAsync<DiagnosticException>(() => service.AuthorizeBuildAsync(1, default));
        Assert.Throws<DiagnosticException>(() => service.ListConfigurations());
    }
}
