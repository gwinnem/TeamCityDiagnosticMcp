using System.Net;
using System.Net.Http.Headers;
using System.Text;
using TeamCityDiagnosticMcp.Core;
using TeamCityDiagnosticMcp.TeamCity;
using Xunit;

namespace TeamCityDiagnosticMcp.IntegrationTests;

/// <summary>Scripted handler: returns queued responses and records requests.</summary>
internal sealed class ScriptedHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _script = new();
    public List<HttpRequestMessage> Requests { get; } = new();

    public ScriptedHandler Enqueue(Func<HttpRequestMessage, HttpResponseMessage> response)
    {
        _script.Enqueue(response);
        return this;
    }

    public ScriptedHandler Enqueue(HttpResponseMessage response) => Enqueue(_ => response);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        if (_script.Count == 0)
        {
            throw new InvalidOperationException("No scripted response left.");
        }

        return Task.FromResult(_script.Dequeue()(request));
    }
}

public class HttpTransportTests
{
    private const string Token = "tok-secret-123456";

    private static (TeamCityHttpClient Client, ScriptedHandler Handler, List<TimeSpan> Delays) Create(LimitsOptions? limits = null)
    {
        var handler = new ScriptedHandler();
        var delays = new List<TimeSpan>();
        var http = new HttpClient(handler);
        var client = new TeamCityHttpClient(
            () => http,
            TeamCityUrlPolicy.Create("https://tc.example.com"),
            new TeamCityCredentials(Token),
            limits ?? LimitsOptions.Defaults,
            (d, _) =>
            {
                delays.Add(d);
                return Task.CompletedTask;
            });
        return (client, handler, delays);
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK, string mediaType = "application/json")
        => new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    private static HttpResponseMessage Status(HttpStatusCode status) => new(status) { Content = new StringContent("secret upstream body") };

    private static readonly IReadOnlyList<KeyValuePair<string, string>> NoQuery = Array.Empty<KeyValuePair<string, string>>();

    [Fact(DisplayName = "SEC-005: requests are GET with bearer auth and JSON accept")]
    public async Task GetsWithBearer()
    {
        var (client, handler, _) = Create();
        handler.Enqueue(Json("{\"version\":\"2025.11\"}"));
        using var doc = await client.GetJsonAsync(EndpointPolicy.Server, NoQuery, default);
        Assert.Equal("2025.11", doc.RootElement.GetProperty("version").GetString());
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
        Assert.Equal(Token, request.Headers.Authorization?.Parameter);
        Assert.Equal("tc.example.com", request.RequestUri?.Host);
    }

    [Fact(DisplayName = "SEC-014: non-allowlisted paths never reach the network")]
    public async Task BlockedPath()
    {
        var (client, handler, _) = Create();
        var ex = await Assert.ThrowsAsync<DiagnosticException>(() => client.GetJsonAsync("/app/rest/users", NoQuery, default));
        Assert.Equal(ErrorCode.InternalError, ex.Code);
        Assert.Empty(handler.Requests);
    }

    [Theory(DisplayName = "SEC-012: redirects are never followed")]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    public async Task Redirects(HttpStatusCode status)
    {
        var (client, handler, _) = Create();
        handler.Enqueue(_ =>
        {
            var response = new HttpResponseMessage(status);
            response.Headers.Location = new Uri("https://evil.example.com/");
            return response;
        });
        var ex = await Assert.ThrowsAsync<DiagnosticException>(() => client.GetJsonAsync(EndpointPolicy.Server, NoQuery, default));
        Assert.Equal(ErrorCode.UpstreamUnavailable, ex.Code);
        Assert.Single(handler.Requests);
        Assert.DoesNotContain("evil.example.com", ex.Message, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "SEC-032: HTTP failures map to stable codes without upstream bodies")]
    [InlineData(HttpStatusCode.Unauthorized, ErrorCode.Unauthenticated)]
    [InlineData(HttpStatusCode.Forbidden, ErrorCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound, ErrorCode.NotFound)]
    [InlineData(HttpStatusCode.BadRequest, ErrorCode.UpstreamUnavailable)]
    [InlineData(HttpStatusCode.InternalServerError, ErrorCode.UpstreamUnavailable)]
    public async Task StatusMapping(HttpStatusCode status, ErrorCode expected)
    {
        var (client, handler, _) = Create();
        handler.Enqueue(Status(status));
        var ex = await Assert.ThrowsAsync<DiagnosticException>(() => client.GetJsonAsync(EndpointPolicy.Server, NoQuery, default));
        Assert.Equal(expected, ex.Code);
        Assert.DoesNotContain("secret upstream body", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, ex.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "SEC-033: 429 honours Retry-After then succeeds")]
    public async Task RetryAfter()
    {
        var (client, handler, delays) = Create();
        handler.Enqueue(_ =>
        {
            var response = Status((HttpStatusCode)429);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return response;
        });
        handler.Enqueue(Json("{}"));
        using var doc = await client.GetJsonAsync(EndpointPolicy.Server, NoQuery, default);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains(delays, d => d >= TimeSpan.FromSeconds(7));
    }

    [Fact(DisplayName = "SEC-033: retries are bounded and the error is retryable")]
    public async Task RetriesBounded()
    {
        var (client, handler, _) = Create();
        for (var i = 0; i < 5; i++)
        {
            handler.Enqueue(Status(HttpStatusCode.ServiceUnavailable));
        }

        var ex = await Assert.ThrowsAsync<DiagnosticException>(() => client.GetJsonAsync(EndpointPolicy.Server, NoQuery, default));
        Assert.Equal(ErrorCode.UpstreamUnavailable, ex.Code);
        Assert.True(ex.Retryable);
        Assert.Equal(LimitsOptions.MaxRetriesHardMax + 1, handler.Requests.Count);
    }

    [Fact(DisplayName = "SEC-033: an excessive Retry-After is not waited for")]
    public async Task HugeRetryAfter()
    {
        var (client, handler, delays) = Create();
        handler.Enqueue(_ =>
        {
            var response = Status((HttpStatusCode)429);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(1));
            return response;
        });
        var ex = await Assert.ThrowsAsync<DiagnosticException>(() => client.GetJsonAsync(EndpointPolicy.Server, NoQuery, default));
        Assert.Equal(3600, ex.RetryAfterSeconds);
        Assert.Empty(delays);
        Assert.Single(handler.Requests);
    }

    [Fact(DisplayName = "SEC-034: unexpected content type is rejected")]
    public async Task ContentType()
    {
        var (client, handler, _) = Create();
        handler.Enqueue(Json("<html/>", mediaType: "text/html"));
        var ex = await Assert.ThrowsAsync<DiagnosticException>(() => client.GetJsonAsync(EndpointPolicy.Server, NoQuery, default));
        Assert.Equal(ErrorCode.UpstreamUnavailable, ex.Code);
    }

    [Fact(DisplayName = "SEC-034: malformed JSON is an upstream error")]
    public async Task MalformedJson()
    {
        var (client, handler, _) = Create();
        handler.Enqueue(Json("{ not json"));
        var ex = await Assert.ThrowsAsync<DiagnosticException>(() => client.GetJsonAsync(EndpointPolicy.Server, NoQuery, default));
        Assert.Equal(ErrorCode.UpstreamUnavailable, ex.Code);
    }

    [Fact(DisplayName = "SEC-028: oversized JSON bodies are refused")]
    public async Task Oversized()
    {
        var (client, handler, _) = Create(LimitsOptions.Defaults with { MaxUpstreamBodyBytes = 64 });
        handler.Enqueue(Json("{\"x\":\"" + new string('a', 500) + "\"}"));
        var ex = await Assert.ThrowsAsync<DiagnosticException>(() => client.GetJsonAsync(EndpointPolicy.Server, NoQuery, default));
        Assert.Equal(ErrorCode.LimitExceeded, ex.Code);
    }

    [Fact(DisplayName = "SEC-028: log streaming stops at the byte budget")]
    public async Task LogByteBudget()
    {
        var (client, handler, _) = Create();
        handler.Enqueue(Json(string.Join('\n', Enumerable.Range(1, 1000).Select(i => "line " + i)), mediaType: "text/plain"));
        var lines = new List<string>();
        var result = await client.StreamLinesAsync(EndpointPolicy.BuildLog, new[] { new KeyValuePair<string, string>("buildId", "1") }, 4000, 100, (l, _) => { lines.Add(l); return true; }, default);
        Assert.True(result.ByteLimitReached);
        Assert.False(result.ReachedEnd);
        Assert.InRange(lines.Count, 1, 40);
    }

    [Fact(DisplayName = "SEC-030: log lines are split on CR, LF and CRLF and long lines are truncated")]
    public async Task LogLines()
    {
        var (client, handler, _) = Create();
        handler.Enqueue(Json("a\r\nb\rc\n" + new string('x', 50), mediaType: "text/plain"));
        var lines = new List<(string Text, bool Truncated)>();
        var result = await client.StreamLinesAsync(EndpointPolicy.BuildLog, new[] { new KeyValuePair<string, string>("buildId", "1") }, 10, 1_000_000, (l, t) => { lines.Add((l, t)); return true; }, default);
        Assert.True(result.ReachedEnd);
        Assert.Equal(new[] { "a", "b", "c", new string('x', 10) }, lines.Select(l => l.Text).ToArray());
        Assert.True(lines[^1].Truncated);
        Assert.False(lines[0].Truncated);
    }

    [Fact(DisplayName = "SEC-030: the line callback can stop the scan")]
    public async Task LogCallbackStops()
    {
        var (client, handler, _) = Create();
        handler.Enqueue(Json("1\n2\n3\n4", mediaType: "text/plain"));
        var count = 0;
        var result = await client.StreamLinesAsync(EndpointPolicy.BuildLog, new[] { new KeyValuePair<string, string>("buildId", "1") }, 100, 1000, (_, _) => ++count < 2, default);
        Assert.Equal(2, count);
        Assert.False(result.ReachedEnd);
    }

    [Fact(DisplayName = "SEC-034: a log with an unexpected content type is rejected")]
    public async Task LogContentType()
    {
        var (client, handler, _) = Create();
        handler.Enqueue(Json("{}", mediaType: "application/json"));
        await Assert.ThrowsAsync<DiagnosticException>(() => client.StreamLinesAsync(EndpointPolicy.BuildLog, new[] { new KeyValuePair<string, string>("buildId", "1") }, 100, 1000, (_, _) => true, default));
    }

    [Fact(DisplayName = "SEC-013: network failures are retried and then reported as upstream errors")]
    public async Task NetworkFailure()
    {
        var (client, handler, _) = Create();
        for (var i = 0; i < 3; i++)
        {
            handler.Enqueue(_ => throw new HttpRequestException("boom with " + Token));
        }

        var ex = await Assert.ThrowsAsync<DiagnosticException>(() => client.GetJsonAsync(EndpointPolicy.Server, NoQuery, default));
        Assert.Equal(ErrorCode.UpstreamUnavailable, ex.Code);
        Assert.DoesNotContain(Token, ex.Message, StringComparison.Ordinal);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact(DisplayName = "SEC-005: caller cancellation is propagated, not converted")]
    public async Task Cancellation()
    {
        var (client, _, _) = Create();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetJsonAsync(EndpointPolicy.Server, NoQuery, cts.Token));
    }
}
