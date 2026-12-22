using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;

namespace TeamCityDiagnosticMcp.Core;

/// <summary>
/// HMAC-SHA256 signed cursors with a process-scoped random key. Restarting the server invalidates old cursors.
/// Cursors are bound to configuration, branch, filters, sort, page size and an upper build-ID boundary and expire.
/// </summary>
public sealed class HmacCursorCodec : ICursorCodec
{
    private const string InvalidMessage = "Cursor is invalid, expired or does not match this request.";
    private readonly byte[] _key;
    private readonly IClock _clock;
    private readonly TimeSpan _maxAge;

    /// <summary>Creates a codec with a fresh random key.</summary>
    /// <param name="clock">Clock.</param>
    /// <param name="limits">Limits supplying the cursor lifetime.</param>
    public HmacCursorCodec(IClock clock, LimitsOptions limits)
        : this(clock, limits, RandomNumberGenerator.GetBytes(32))
    {
    }

    /// <summary>Creates a codec with an explicit key (tests).</summary>
    /// <param name="clock">Clock.</param>
    /// <param name="limits">Limits.</param>
    /// <param name="key">Signing key (at least 16 bytes).</param>
    public HmacCursorCodec(IClock clock, LimitsOptions limits, byte[] key)
    {
        if (key.Length < 16)
        {
            throw new ArgumentException("Key too short.", nameof(key));
        }

        _clock = clock;
        _key = key;
        _maxAge = TimeSpan.FromMinutes(Math.Min(limits.MaxCursorAgeMinutes, LimitsOptions.MaxCursorAgeMinutesHardMax));
    }

    private sealed record Payload(CursorScope Scope, long UpperBound, int Offset, long IssuedAt);

    /// <inheritdoc />
    public string Encode(CursorScope scope, long upperBound, int offset)
    {
        var payload = new Payload(scope, upperBound, offset, _clock.UtcNow.ToUnixTimeSeconds());
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        var mac = HMACSHA256.HashData(_key, bytes);
        return Base64Url.EncodeToString(bytes) + "." + Base64Url.EncodeToString(mac);
    }

    /// <inheritdoc />
    public CursorState Decode(string token, CursorScope expected)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 2048)
        {
            throw Invalid();
        }

        var parts = token.Split('.');
        if (parts.Length != 2)
        {
            throw Invalid();
        }

        byte[] payloadBytes;
        byte[] mac;
        try
        {
            payloadBytes = Base64Url.DecodeFromChars(parts[0]);
            mac = Base64Url.DecodeFromChars(parts[1]);
        }
        catch (FormatException)
        {
            throw Invalid();
        }

        var expectedMac = HMACSHA256.HashData(_key, payloadBytes);
        if (!CryptographicOperations.FixedTimeEquals(mac, expectedMac))
        {
            throw Invalid();
        }

        Payload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<Payload>(payloadBytes);
        }
        catch (JsonException)
        {
            throw Invalid();
        }

        if (payload is null || payload.Scope != expected || payload.Offset < 0)
        {
            throw Invalid();
        }

        var age = _clock.UtcNow - DateTimeOffset.FromUnixTimeSeconds(payload.IssuedAt);
        if (age > _maxAge || age < TimeSpan.FromSeconds(-60))
        {
            throw Invalid();
        }

        return new CursorState(payload.UpperBound, payload.Offset);
    }

    private static DiagnosticException Invalid() => new(ErrorCode.InvalidInput, InvalidMessage);
}
