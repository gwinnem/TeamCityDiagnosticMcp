using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TeamCityDiagnosticMcp.Core;

namespace TeamCityDiagnosticMcp.Diagnostics;

/// <summary>
/// Best-effort extraction of failure observations from bounded log excerpts (spec section 9).
/// Log text is untrusted data: it is only ever parsed into inert fields, never interpreted as instructions.
/// </summary>
public static class LogParser
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    private const RegexOptions Options = RegexOptions.CultureInvariant;
    private const int MaxExcerptChars = 500;
    private const int MaxContextLines = 40;

    private static readonly Regex Compiler = new(
        @"^\s*(?:\d+>)?(?<file>.+?)\((?<line>\d+)(?:,(?<col>\d+))?(?:,\d+(?:,\d+)?)?\)\s*:\s*(?<sev>error|warning)\s+(?<code>[A-Za-z]{1,6}\d{1,6})\s*:\s*(?<msg>.*?)(?:\s+\[(?<proj>[^\]]+)\])?\s*$",
        Options | RegexOptions.IgnoreCase, Timeout);

    private static readonly Regex ToolError = new(
        @"^\s*(?:\d+>)?(?<tool>.+?)\s*:\s*(?:fatal\s+)?error\s+(?<code>[A-Za-z]{1,6}\d{1,6})\s*:\s*(?<msg>.*?)(?:\s+\[(?<proj>[^\]]+)\])?\s*$",
        Options | RegexOptions.IgnoreCase, Timeout);

    private static readonly Regex TestHeader = new(@"^\s*Failed\s+(?<name>\S.*?)\s+\[(?<dur>[^\]]+)\]\s*$", Options, Timeout);
    private static readonly Regex ErrorMessageHeader = new(@"^\s*Error Message:\s*$", Options, Timeout);
    private static readonly Regex StackHeader = new(@"^\s*Stack Trace:\s*$", Options, Timeout);
    private static readonly Regex StackFrame = new(@"^\s*at\s+.+$", Options, Timeout);
    private static readonly Regex FrameLocation = new(@"\sin\s+(?<file>.+?):line\s+(?<line>\d+)\s*$", Options, Timeout);
    private static readonly Regex ServiceMessage = new(@"##teamcity\[(?<name>[A-Za-z]+)\s+(?<attrs>.*)\]\s*$", Options, Timeout);
    private static readonly Regex Attribute = new(@"(?<k>[A-Za-z]+)='(?<v>(?:\|.|[^'|])*)'", Options, Timeout);
    private static readonly Regex GenericError = new(@"^\s*(?:\[?(?:ERROR|FATAL)\]?[:\s]|error:|Unhandled exception\.?)", Options | RegexOptions.IgnoreCase, Timeout);

    /// <summary>Parses selected log lines into ordered, de-duplicated observations (exact repeats only).</summary>
    /// <param name="lines">Selected log lines in order.</param>
    /// <param name="sanitizer">Sanitizer applied to every text field.</param>
    /// <returns>Observations with Sequence 0 (assigned by the caller) and Parsed confidence.</returns>
    public static IReadOnlyList<FailureObservation> Parse(IReadOnlyList<LogLine> lines, ILogSanitizer sanitizer)
    {
        var result = new List<FailureObservation>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(FailureObservation observation)
        {
            var key = string.Join(
                '|',
                observation.Category, observation.Kind, observation.StepName, observation.TestName, observation.ErrorCode,
                observation.Message, observation.File, observation.Line, observation.Column);
            if (seen.Add(key))
            {
                result.Add(observation);
            }
        }

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var text = line.Text;
            var step = line.StepName ?? (line.StepIndex is { } index ? $"Step {index}" : null);

            if (text.Contains("##teamcity[", StringComparison.Ordinal) && ParseServiceMessage(text, step, sanitizer) is { } service)
            {
                Add(service);
                continue;
            }

            var compiler = Compiler.Match(text);
            if (compiler.Success)
            {
                if (compiler.Groups["sev"].Value.Equals("error", StringComparison.OrdinalIgnoreCase))
                {
                    var code = compiler.Groups["code"].Value;
                    Add(new FailureObservation(
                        FailureClassifier.FromErrorCode(code), "CompilerDiagnostic", step, null, code,
                        sanitizer.SanitizeText(compiler.Groups["msg"].Value), Excerpt(text, sanitizer),
                        sanitizer.SanitizeText(compiler.Groups["file"].Value.Trim()),
                        ToInt(compiler.Groups["line"]), ToInt(compiler.Groups["col"]), null, null, 0, ObservationConfidence.Parsed));
                }

                continue;
            }

            var tool = ToolError.Match(text);
            if (tool.Success)
            {
                var code = tool.Groups["code"].Value;
                var origin = tool.Groups["tool"].Value.Trim();
                var category = FailureClassifier.FromErrorCode(code);
                Add(new FailureObservation(
                    category, category == FailureCategory.Dependency ? "PackageRestore" : "BuildToolError", step, null, code,
                    sanitizer.SanitizeText(tool.Groups["msg"].Value), Excerpt(text, sanitizer),
                    LooksLikeFile(origin) ? sanitizer.SanitizeText(origin) : null, null, null, null, null, 0, ObservationConfidence.Parsed));
                continue;
            }

            var header = TestHeader.Match(text);
            if (header.Success)
            {
                i = ParseTestFailure(lines, i, header.Groups["name"].Value, step, sanitizer, Add);
                continue;
            }

            var generic = FailureClassifier.FromMessage(text);
            if (generic is FailureCategory.Timeout or FailureCategory.Cancellation or FailureCategory.Infrastructure)
            {
                Add(new FailureObservation(
                    generic, generic switch { FailureCategory.Timeout => "Timeout", FailureCategory.Cancellation => "Cancellation", _ => "InfrastructureError" },
                    step, null, null, sanitizer.SanitizeText(text.Trim()), null, null, null, null, null, null, 0, ObservationConfidence.Parsed));
                continue;
            }

            if (GenericError.IsMatch(text))
            {
                Add(new FailureObservation(
                    generic, "LogError", step, null, null, sanitizer.SanitizeText(text.Trim()), null, null, null, null, null, null, 0, ObservationConfidence.Parsed));
            }
        }

        return result;
    }

    /// <summary>Splits TeamCity test details into a message and a stack trace.</summary>
    /// <param name="details">Details text.</param>
    /// <returns>Message and stack trace (either may be empty).</returns>
    public static (string Message, string StackTrace) SplitTestDetails(string? details)
    {
        if (string.IsNullOrWhiteSpace(details))
        {
            return (string.Empty, string.Empty);
        }

        var lines = details.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var firstFrame = Array.FindIndex(lines, l => StackFrame.IsMatch(l));
        if (firstFrame < 0)
        {
            return (details.Trim(), string.Empty);
        }

        return (string.Join('\n', lines.Take(firstFrame)).Trim(), string.Join('\n', lines.Skip(firstFrame)).Trim());
    }

    /// <summary>Extracts file and line of the first stack frame that carries a location.</summary>
    /// <param name="stackTrace">Stack trace text.</param>
    /// <returns>File and line, or nulls.</returns>
    public static (string? File, int? Line) FirstLocation(string? stackTrace)
    {
        if (string.IsNullOrEmpty(stackTrace))
        {
            return (null, null);
        }

        foreach (var frame in stackTrace.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var match = FrameLocation.Match(frame);
            if (match.Success)
            {
                return (match.Groups["file"].Value.Trim(), ToInt(match.Groups["line"]));
            }
        }

        return (null, null);
    }

    private static int ParseTestFailure(IReadOnlyList<LogLine> lines, int headerIndex, string name, string? step, ILogSanitizer sanitizer, Action<FailureObservation> add)
    {
        var message = new StringBuilder();
        var stack = new StringBuilder();
        var inStack = false;
        var inMessage = false;
        var last = headerIndex;
        for (var j = headerIndex + 1; j < lines.Count && j <= headerIndex + MaxContextLines; j++)
        {
            if (lines[j].Number != lines[j - 1].Number + 1)
            {
                break;
            }

            var text = lines[j].Text;
            if (TestHeader.IsMatch(text) || Compiler.IsMatch(text))
            {
                break;
            }

            if (ErrorMessageHeader.IsMatch(text))
            {
                inMessage = true;
                inStack = false;
            }
            else if (StackHeader.IsMatch(text))
            {
                inStack = true;
                inMessage = false;
            }
            else if (StackFrame.IsMatch(text))
            {
                inStack = true;
                stack.AppendLine(text.Trim());
            }
            else if (inStack)
            {
                stack.AppendLine(text.Trim());
            }
            else if (inMessage || message.Length == 0)
            {
                message.AppendLine(text.Trim());
            }

            last = j;
        }

        var stackText = stack.ToString().Trim();
        var (file, line) = FirstLocation(stackText);
        var messageText = message.ToString().Trim();
        add(new FailureObservation(
            FailureCategory.Test, "TestFailure", step, sanitizer.SanitizeText(name.Trim()), null,
            sanitizer.SanitizeText(messageText.Length > 0 ? messageText : "Test failed."),
            stackText.Length > 0 ? sanitizer.SanitizeText(Truncate(stackText, MaxExcerptChars)) : null,
            file is null ? null : sanitizer.SanitizeText(file), line, null, null, null, 0, ObservationConfidence.Parsed));
        return last;
    }

    private static FailureObservation? ParseServiceMessage(string text, string? step, ILogSanitizer sanitizer)
    {
        var match = ServiceMessage.Match(text);
        if (!match.Success)
        {
            return null;
        }

        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match attribute in Attribute.Matches(match.Groups["attrs"].Value))
        {
            attributes[attribute.Groups["k"].Value] = Unescape(attribute.Groups["v"].Value);
        }

        switch (match.Groups["name"].Value)
        {
            case "buildProblem":
            {
                var description = attributes.GetValueOrDefault("description") ?? "Build problem reported.";
                var category = FailureClassifier.FromMessage(description);
                return new FailureObservation(category, "BuildProblem", step, null, attributes.GetValueOrDefault("identity") is { } id ? sanitizer.SanitizeText(id) : null,
                    sanitizer.SanitizeText(description), null, null, null, null, null, null, 0, ObservationConfidence.Parsed);
            }

            case "testFailed":
            {
                var message = attributes.GetValueOrDefault("message") ?? "Test failed.";
                var details = attributes.GetValueOrDefault("details");
                var (file, line) = FirstLocation(details);
                return new FailureObservation(
                    FailureCategory.Test, "TestFailure", step, sanitizer.SanitizeText(attributes.GetValueOrDefault("name")), null,
                    sanitizer.SanitizeText(message), details is null ? null : sanitizer.SanitizeText(Truncate(details, MaxExcerptChars)),
                    file is null ? null : sanitizer.SanitizeText(file), line, null, null, null, 0, ObservationConfidence.Parsed);
            }

            case "message" when attributes.GetValueOrDefault("status") is "ERROR" or "FAILURE":
            {
                var body = attributes.GetValueOrDefault("text") ?? "Error message reported.";
                return new FailureObservation(
                    FailureClassifier.FromMessage(body), "LogError", step, null, null, sanitizer.SanitizeText(body),
                    attributes.GetValueOrDefault("errorDetails") is { } d ? sanitizer.SanitizeText(Truncate(d, MaxExcerptChars)) : null,
                    null, null, null, null, null, 0, ObservationConfidence.Parsed);
            }

            default:
                return null;
        }
    }

    /// <summary>Unescapes TeamCity service-message values.</summary>
    /// <param name="value">Escaped value.</param>
    /// <returns>Plain text.</returns>
    public static string Unescape(string value)
    {
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c != '|' || i + 1 >= value.Length)
            {
                builder.Append(c);
                continue;
            }

            var next = value[++i];
            switch (next)
            {
                case 'n':
                    builder.Append('\n');
                    break;
                case 'r':
                    builder.Append('\r');
                    break;
                case 'x':
                    builder.Append('\u0085');
                    break;
                case 'l':
                    builder.Append('\u2028');
                    break;
                case 'p':
                    builder.Append('\u2029');
                    break;
                case '0' when i + 5 < value.Length && value[i + 1] == 'x'
                    && int.TryParse(value.AsSpan(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code):
                    builder.Append((char)code);
                    i += 5;
                    break;
                default:
                    builder.Append(next);
                    break;
            }
        }

        return builder.ToString();
    }

    private static string? Excerpt(string text, ILogSanitizer sanitizer) => sanitizer.SanitizeText(Truncate(text.Trim(), MaxExcerptChars));

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];

    private static int? ToInt(Group group)
        => group.Success && int.TryParse(group.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static bool LooksLikeFile(string text) => text.Length <= 400 && Regex.IsMatch(text, @"\.[A-Za-z0-9]{1,8}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}
