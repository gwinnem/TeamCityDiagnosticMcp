using System.Text.RegularExpressions;

namespace TeamCityDiagnosticMcp.Core;

/// <summary>Tracks <c>[Step n/m]</c> markers and step headers while log lines stream past.</summary>
public abstract class StepTrackingSelector : ILogLineSelector
{
    private static readonly Regex StepMarker = new(@"\[Step (?<n>\d{1,4})/\d{1,4}\]", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex StepHeader = new(@"^\s*(?:\[[0-9:]+\])?\s*Step (?<n>\d{1,4})/\d{1,4}:\s*(?<name>.{1,200}?)\s*$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <inheritdoc />
    public int? CurrentStepIndex { get; private set; }

    /// <inheritdoc />
    public string? CurrentStepName { get; private set; }

    /// <inheritdoc />
    public bool Accept(string line)
    {
        var header = StepHeader.Match(line);
        if (header.Success)
        {
            CurrentStepIndex = int.Parse(header.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture);
            CurrentStepName = header.Groups["name"].Value;
        }
        else
        {
            var marker = StepMarker.Match(line);
            if (marker.Success)
            {
                var index = int.Parse(marker.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (index != CurrentStepIndex)
                {
                    CurrentStepIndex = index;
                    CurrentStepName = null;
                }
            }
        }

        return Select(line);
    }

    /// <summary>Decides whether the line is selected after step context was updated.</summary>
    /// <param name="line">Raw line.</param>
    /// <returns>True to include.</returns>
    protected abstract bool Select(string line);
}

/// <summary>Selects lines by an optional literal filter and an optional step index. The filter is never a regex (no ReDoS).</summary>
public sealed class FilterStepSelector : StepTrackingSelector
{
    private readonly string? _filter;
    private readonly int? _step;

    /// <summary>Creates the selector.</summary>
    /// <param name="filter">Case-insensitive literal substring.</param>
    /// <param name="stepIndex">1-based step index.</param>
    public FilterStepSelector(string? filter, int? stepIndex)
    {
        _filter = filter;
        _step = stepIndex;
    }

    /// <inheritdoc />
    protected override bool Select(string line)
    {
        if (_step is not null && CurrentStepIndex != _step)
        {
            return false;
        }

        return _filter is null || line.Contains(_filter, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Selects error-like lines and their multi-line context for the fallback failure scan.</summary>
public sealed class ErrorLineSelector : StepTrackingSelector
{
    private static readonly Regex Interesting = new(
        @"\b(?:error|fatal error)\s+[A-Za-z]{1,6}\d{1,6}\s*:|:\s*error\b|^\s*at\s+\S|^\s*(?:Failed\s+\S|Error Message:|Stack Trace:|Assert\.)|\bBuild FAILED\b|(?:timed out|timeout expired|execution timeout|canceled|cancelled)|(?:no space left|connection refused|unable to resolve host|agent .{0,20}(?:disconnected|lost))|##teamcity\[(?:buildProblem|testFailed|message)|^\s*(?:\[?ERROR\]?|FATAL|Unhandled exception)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        TimeSpan.FromSeconds(1));

    /// <inheritdoc />
    protected override bool Select(string line) => Interesting.IsMatch(line);
}
