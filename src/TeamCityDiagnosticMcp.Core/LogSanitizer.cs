using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TeamCityDiagnosticMcp.Core;

/// <summary>
/// Heuristic sanitizer. It strips ANSI escapes and control characters, repairs malformed UTF-16 and redacts
/// the configured token plus known secret patterns. Unknown secret formats may escape (documented residual risk).
/// A regex timeout fails closed by raising an exception instead of returning unsanitized text.
/// </summary>
public sealed class LogSanitizer : ILogSanitizer
{
    /// <summary>Replacement text for redacted values.</summary>
    public const string Redacted = "[REDACTED]";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private const RegexOptions Options = RegexOptions.CultureInvariant;

    private static readonly Regex Ansi = new(@"\x1B\[[0-?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(?:\x07|\x1B\\)|\x1B[@-Z\\-_]", Options, Timeout);
    private static readonly Regex Control = new(@"[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]", Options, Timeout);

    private static readonly (Regex Pattern, string Replacement)[] Rules =
    {
        (new Regex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z ]*PRIVATE KEY-----|$)", Options, Timeout), Redacted),
        (new Regex(@"\b(Bearer|Basic)\s+[A-Za-z0-9\-._~+/=]{8,}", Options | RegexOptions.IgnoreCase, Timeout), "$1 " + Redacted),
        (new Regex(@"eyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]*", Options, Timeout), Redacted),
        (new Regex(@"(?<=://)[^/\s@]+@", Options, Timeout), Redacted + "@"),
        (new Regex(@"\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|glpat-[A-Za-z0-9_\-]{16,}|xox[abprs]-[A-Za-z0-9\-]{10,}|AKIA[0-9A-Z]{16}|AIza[0-9A-Za-z_\-]{30,}|sk-[A-Za-z0-9]{20,}|npm_[A-Za-z0-9]{30,})\b", Options, Timeout), Redacted),
        (new Regex(@"credentialsJSON:[0-9A-Fa-f\-]{8,}", Options, Timeout), "credentialsJSON:" + Redacted),
        (new Regex(
            @"(?<key>""?[A-Za-z0-9_.\-]*(?:password|passwd|pwd|secret|token|apikey|api[_\-]key|access[_\-]?key|accountkey|sharedaccesskey|private[_\-]?key|credential|connectionstring|authorization)[A-Za-z0-9_.\-]*""?)\s*(?<sep>[:=])\s*(?<val>""[^""]*""|'[^']*'|[^\s;,&]+)",
            Options | RegexOptions.IgnoreCase, Timeout), "${key}${sep}" + Redacted)
    };

    private readonly string[] _literals;

    /// <summary>Creates a sanitizer that also redacts exact secret values (for example the TeamCity token).</summary>
    /// <param name="literalSecrets">Exact values to redact; values shorter than 6 characters are ignored.</param>
    public LogSanitizer(IEnumerable<string>? literalSecrets = null)
    {
        _literals = (literalSecrets ?? Array.Empty<string>())
            .Where(s => !string.IsNullOrEmpty(s) && s.Length >= 6)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    /// <inheritdoc />
    public string SanitizeText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var value = RepairSurrogates(text);
        value = Ansi.Replace(value, string.Empty);
        value = Control.Replace(value, string.Empty);
        foreach (var literal in _literals)
        {
            value = value.Replace(literal, Redacted, StringComparison.Ordinal);
        }

        foreach (var (pattern, replacement) in Rules)
        {
            value = pattern.Replace(value, replacement);
        }

        return value;
    }

    /// <inheritdoc />
    public string SanitizeLine(string? text, int maxChars, out bool truncated)
    {
        truncated = false;
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var raw = text;
        if (raw.Length > maxChars)
        {
            raw = raw[..maxChars];
            truncated = true;
        }

        return SanitizeText(raw);
    }

    private static string RepairSurrogates(string text)
    {
        StringBuilder? builder = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var valid = true;
            if (char.IsHighSurrogate(c))
            {
                valid = i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
            }
            else if (char.IsLowSurrogate(c))
            {
                valid = i > 0 && char.IsHighSurrogate(text[i - 1]);
            }

            if (!valid && builder is null)
            {
                builder = new StringBuilder(text, 0, i, text.Length);
            }

            if (builder is not null)
            {
                builder.Append(valid ? c : '\uFFFD');
            }
        }

        return builder?.ToString() ?? text;
    }
}

/// <summary>Walks a JSON tree and sanitizes every string value (SEC-020). Server-generated fields are skipped.</summary>
public sealed class ResultSanitizer
{
    private static readonly HashSet<string> Skipped = new(StringComparer.Ordinal) { "nextCursor", "correlationId", "schemaVersion", "code" };
    private readonly ILogSanitizer _sanitizer;

    /// <summary>Creates the result sanitizer.</summary>
    /// <param name="sanitizer">Text sanitizer.</param>
    public ResultSanitizer(ILogSanitizer sanitizer)
    {
        _sanitizer = sanitizer;
    }

    /// <summary>Sanitizes a node tree in place and returns it.</summary>
    /// <param name="node">Root node.</param>
    /// <returns>The sanitized root.</returns>
    public JsonNode? Sanitize(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    var child = obj[key];
                    if (child is JsonValue value && value.TryGetValue<string>(out var text))
                    {
                        if (!Skipped.Contains(key))
                        {
                            obj[key] = _sanitizer.SanitizeText(text);
                        }
                    }
                    else
                    {
                        Sanitize(child);
                    }
                }

                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue item && item.TryGetValue<string>(out var itemText))
                    {
                        array[i] = _sanitizer.SanitizeText(itemText);
                    }
                    else
                    {
                        Sanitize(array[i]);
                    }
                }

                break;
        }

        return node;
    }
}
