using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using TeamCityDiagnosticMcp.Core;

namespace TeamCityDiagnosticMcp.TeamCity;

/// <summary>Result of streaming text lines from an upstream response.</summary>
/// <param name="ReachedEnd">Whether the end of the body was reached.</param>
/// <param name="ByteLimitReached">Whether the upstream byte budget stopped the read.</param>
public sealed record LogStreamResult(bool ReachedEnd, bool ByteLimitReached);

/// <summary>Low-level, origin-locked read-only transport.</summary>
public interface ITeamCityTransport
{
    /// <summary>GETs a JSON document from an allowlisted endpoint.</summary>
    /// <param name="path">Allowlisted internal path.</param>
    /// <param name="query">Query parameters.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The parsed document (caller disposes).</returns>
    Task<JsonDocument> GetJsonAsync(string path, IReadOnlyList<KeyValuePair<string, string>> query, CancellationToken cancellationToken);

    /// <summary>Streams a text body line by line within a byte budget.</summary>
    /// <param name="path">Allowlisted internal path.</param>
    /// <param name="query">Query parameters.</param>
    /// <param name="maxLineChars">Maximum characters kept per line.</param>
    /// <param name="maxBytes">Upstream byte budget.</param>
    /// <param name="onLine">Callback (text, truncated); return false to stop.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Stream statistics.</returns>
    Task<LogStreamResult> StreamLinesAsync(string path, IReadOnlyList<KeyValuePair<string, string>> query, int maxLineChars, long maxBytes, Func<string, bool, bool> onLine, CancellationToken cancellationToken);
}

/// <summary>
/// Hardened HTTP transport: GET only, origin locked, no redirects, bounded bodies and retries,
/// Retry-After honoured, no response bodies ever copied into errors (SEC-012..017, SEC-028, SEC-032..034, SEC-046).
/// </summary>
public sealed class TeamCityHttpClient : ITeamCityTransport
{
    private static readonly TimeSpan MaxRetryAfterWait = TimeSpan.FromSeconds(30);

    private readonly Func<HttpClient> _clientFactory;
    private readonly TeamCityUrlPolicy _urls;
    private readonly TeamCityCredentials _credentials;
    private readonly LimitsOptions _limits;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SemaphoreSlim _gate;

    /// <summary>Creates the transport.</summary>
    /// <param name="clientFactory">Supplies the HttpClient (handler lifetime managed by IHttpClientFactory).</param>
    /// <param name="urls">URL policy / origin lock.</param>
    /// <param name="credentials">Credentials.</param>
    /// <param name="limits">Limits.</param>
    /// <param name="delay">Delay function (tests inject an instant one).</param>
    public TeamCityHttpClient(Func<HttpClient> clientFactory, TeamCityUrlPolicy urls, TeamCityCredentials credentials, LimitsOptions limits, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _clientFactory = clientFactory;
        _urls = urls;
        _credentials = credentials;
        _limits = limits;
        _delay = delay ?? Task.Delay;
        _gate = new SemaphoreSlim(Math.Clamp(limits.MaxConcurrentRequests, 1, LimitsOptions.MaxConcurrentRequestsHardMax));
    }

    /// <inheritdoc />
    public Task<JsonDocument> GetJsonAsync(string path, IReadOnlyList<KeyValuePair<string, string>> query, CancellationToken cancellationToken)
        => SendAsync(path, query, "application/json", async (response, token) =>
        {
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase))
            {
                throw Upstream("TeamCity returned an unexpected content type.");
            }

            var declared = response.Content.Headers.ContentLength;
            if (declared is > LimitsOptions.MaxUpstreamBodyBytesHardMax || declared > _limits.MaxUpstreamBodyBytes)
            {
                throw new DiagnosticException(ErrorCode.LimitExceeded, "The TeamCity response exceeds the configured size limit.");
            }

            await using var raw = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var limited = new LimitedReadStream(raw, _limits.MaxUpstreamBodyBytes, throwOnLimit: true);
            try
            {
                return await JsonDocument.ParseAsync(limited, new JsonDocumentOptions { MaxDepth = 64 }, token).ConfigureAwait(false);
            }
            catch (JsonException)
            {
                throw Upstream("TeamCity returned malformed JSON.");
            }
        }, cancellationToken);

    /// <inheritdoc />
    public Task<LogStreamResult> StreamLinesAsync(string path, IReadOnlyList<KeyValuePair<string, string>> query, int maxLineChars, long maxBytes, Func<string, bool, bool> onLine, CancellationToken cancellationToken)
        => SendAsync(path, query, "text/plain, application/octet-stream;q=0.5", async (response, token) =>
        {
            var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (!mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(mediaType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            {
                throw Upstream("TeamCity returned an unexpected content type for the build log.");
            }

            var budget = Math.Min(maxBytes, _limits.MaxUpstreamBodyBytes);
            await using var raw = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var limited = new LimitedReadStream(raw, budget, throwOnLimit: false);
            using var reader = new StreamReader(limited, new UTF8Encoding(false, false), detectEncodingFromByteOrderMarks: true, bufferSize: 8192);

            var buffer = new char[4096];
            var line = new StringBuilder();
            var truncated = false;
            var stoppedByCallback = false;
            bool Emit()
            {
                var text = line.ToString();
                var wasTruncated = truncated;
                line.Clear();
                truncated = false;
                return onLine(text, wasTruncated);
            }

            var pendingCr = false;
            while (!stoppedByCallback)
            {
                var read = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                for (var i = 0; i < read && !stoppedByCallback; i++)
                {
                    var c = buffer[i];
                    if (pendingCr)
                    {
                        pendingCr = false;
                        if (c == '\n')
                        {
                            continue;
                        }
                    }

                    if (c == '\n' || c == '\r')
                    {
                        pendingCr = c == '\r';
                        if (!Emit())
                        {
                            stoppedByCallback = true;
                        }

                        continue;
                    }

                    if (line.Length < maxLineChars)
                    {
                        line.Append(c);
                    }
                    else
                    {
                        truncated = true;
                    }
                }
            }

            if (!stoppedByCallback && (line.Length > 0 || truncated))
            {
                Emit();
            }

            return new LogStreamResult(!stoppedByCallback && !limited.LimitReached, limited.LimitReached);
        }, cancellationToken);

    private async Task<T> SendAsync<T>(
        string path,
        IReadOnlyList<KeyValuePair<string, string>> query,
        string accept,
        Func<HttpResponseMessage, CancellationToken, Task<T>> handler,
        CancellationToken cancellationToken)
    {
        EndpointPolicy.EnsureAllowed(path);
        var uri = _urls.CreateApiUri(path, query);
        var maxRetries = Math.Min(_limits.MaxRetries, LimitsOptions.MaxRetriesHardMax);
        var httpTimeout = TimeSpan.FromSeconds(Math.Min(_limits.HttpTimeoutSeconds, LimitsOptions.HttpTimeoutSecondsHardMax));

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var handlerStarted = false;
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _credentials.Token);
                request.Headers.Accept.ParseAdd(accept);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(httpTimeout);

                try
                {
                    using var response = await _clientFactory().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                    var status = (int)response.StatusCode;
                    if (status is >= 300 and < 400)
                    {
                        throw Upstream("TeamCity responded with a redirect, which is never followed.");
                    }

                    switch (status)
                    {
                        case 401:
                            throw new DiagnosticException(ErrorCode.Unauthenticated, "TeamCity rejected the configured credentials (HTTP 401). Check the TEAMCITY_TOKEN environment variable.");
                        case 403:
                            throw new DiagnosticException(ErrorCode.Forbidden, "TeamCity denied access (HTTP 403). Check the token's permissions.");
                        case 404:
                            throw DiagnosticException.NotFound();
                        case 429 or 502 or 503 or 504:
                        {
                            var retryAfter = ReadRetryAfter(response);
                            var delay = Backoff(attempt, retryAfter);
                            if (attempt < maxRetries && delay <= MaxRetryAfterWait)
                            {
                                await _delay(delay, cancellationToken).ConfigureAwait(false);
                                continue;
                            }

                            throw new DiagnosticException(
                                ErrorCode.UpstreamUnavailable,
                                $"TeamCity is temporarily unavailable (HTTP {status}).",
                                retryable: true,
                                retryAfterSeconds: retryAfter is null ? null : (int)Math.Ceiling(retryAfter.Value.TotalSeconds));
                        }
                    }

                    if (status is < 200 or >= 300)
                    {
                        throw Upstream($"TeamCity rejected the request (HTTP {status}).");
                    }

                    handlerStarted = true;
                    return await handler(response, timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    if (!handlerStarted && attempt < maxRetries)
                    {
                        await _delay(Backoff(attempt, null), cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    throw new DiagnosticException(ErrorCode.Timeout, "The TeamCity request timed out.", retryable: true);
                }
                catch (HttpRequestException ex)
                {
                    if (ex.InnerException is AuthenticationException || ex.InnerException?.InnerException is AuthenticationException)
                    {
                        throw new DiagnosticException(ErrorCode.UpstreamUnavailable, "TLS certificate validation failed for the TeamCity server.");
                    }

                    if (!handlerStarted && attempt < maxRetries)
                    {
                        await _delay(Backoff(attempt, null), cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    throw new DiagnosticException(ErrorCode.UpstreamUnavailable, "The TeamCity server could not be reached.", retryable: true);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static TimeSpan? ReadRetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header is null)
        {
            return null;
        }

        if (header.Delta is { } delta)
        {
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        }

        if (header.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }

        return null;
    }

    private static TimeSpan Backoff(int attempt, TimeSpan? retryAfter)
    {
        var exponential = TimeSpan.FromMilliseconds(500 * Math.Pow(2, attempt) + Random.Shared.Next(0, 250));
        return retryAfter is { } ra && ra > exponential ? ra : exponential;
    }

    private static DiagnosticException Upstream(string message) => new(ErrorCode.UpstreamUnavailable, message);
}

/// <summary>Read-only stream that enforces a byte budget on the (decompressed) body.</summary>
internal sealed class LimitedReadStream : Stream
{
    private readonly Stream _inner;
    private readonly long _limit;
    private readonly bool _throwOnLimit;
    private long _bytesRead;

    public LimitedReadStream(Stream inner, long limit, bool throwOnLimit)
    {
        _inner = inner;
        _limit = limit;
        _throwOnLimit = throwOnLimit;
    }

    /// <summary>True once more data than the budget allows was detected.</summary>
    public bool LimitReached { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var allowed = Allowed(buffer.Length);
        if (allowed == 0)
        {
            return ProbeEnd();
        }

        var read = _inner.Read(buffer[..allowed]);
        _bytesRead += read;
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var allowed = Allowed(buffer.Length);
        if (allowed == 0)
        {
            return await ProbeEndAsync(cancellationToken).ConfigureAwait(false);
        }

        var read = await _inner.ReadAsync(buffer[..allowed], cancellationToken).ConfigureAwait(false);
        _bytesRead += read;
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int Allowed(int requested) => (int)Math.Min(requested, Math.Max(0, _limit - _bytesRead));

    private int ProbeEnd()
    {
        var probe = new byte[1];
        return OnProbe(_inner.Read(probe, 0, 1));
    }

    private async ValueTask<int> ProbeEndAsync(CancellationToken cancellationToken)
    {
        var probe = new byte[1];
        return OnProbe(await _inner.ReadAsync(probe.AsMemory(), cancellationToken).ConfigureAwait(false));
    }

    private int OnProbe(int probed)
    {
        if (probed <= 0)
        {
            return 0;
        }

        LimitReached = true;
        if (_throwOnLimit)
        {
            throw new DiagnosticException(ErrorCode.LimitExceeded, "The TeamCity response exceeds the configured size limit.");
        }

        return 0;
    }
}
