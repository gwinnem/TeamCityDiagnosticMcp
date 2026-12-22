using System.Text.RegularExpressions;

namespace TeamCityDiagnosticMcp.Diagnostics;

/// <summary>Maps observed evidence to categories. Categories describe evidence, not root causes.</summary>
public static class FailureClassifier
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;

    private static readonly Regex TimeoutRegex = new(@"\b(?:timed out|timeout expired|execution timeout|exceeded (?:the )?(?:maximum )?(?:execution )?timeout|operation timed out)\b", Options, Timeout);
    private static readonly Regex CancelRegex = new(@"\b(?:build (?:was )?cancell?ed|cancell?ed by|canceled by user)\b", Options, Timeout);
    private static readonly Regex InfraRegex = new(@"\b(?:no space left on device|connection refused|unable to resolve host|agent .{0,20}(?:disconnected|lost)|failed to start build|no compatible agents|disk full|out of memory)\b", Options, Timeout);
    private static readonly Regex DependencyRegex = new(@"\b(?:unable to (?:find|load) package|failed to retrieve information about|unable to load the service index|restore failed|could not resolve (?:package|dependenc)|NU1\d{3})\b", Options, Timeout);
    private static readonly Regex ConfigRegex = new(@"\b(?:unmet requirements|parameter .{0,80} (?:not found|is not defined)|invalid configuration|no build agents available)\b", Options, Timeout);
    private static readonly Regex CompileRegex = new(@"\b(?:compilation error|compile error|build FAILED.*\berror\b|error (?:CS|VB|FS)\d+)\b", Options, Timeout);
    private static readonly Regex TestRegex = new(@"\b(?:tests? failed|failed tests?|test failure)\b", Options, Timeout);

    /// <summary>Classifies a compiler or tool error code by its prefix.</summary>
    /// <param name="code">Code such as CS1002 or NU1101.</param>
    /// <returns>Category.</returns>
    public static FailureCategory FromErrorCode(string? code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return FailureCategory.Unknown;
        }

        var prefix = new string(code.TakeWhile(char.IsLetter).ToArray()).ToUpperInvariant();
        return prefix switch
        {
            "CS" or "VB" or "FS" or "BC" or "CSC" => FailureCategory.Compilation,
            "NU" => FailureCategory.Dependency,
            "NETSDK" => FailureCategory.Configuration,
            _ => FailureCategory.Unknown
        };
    }

    /// <summary>Classifies a TeamCity problem type.</summary>
    /// <param name="type">Problem type, for example TC_EXIT_CODE.</param>
    /// <returns>Category (Unknown when the type is not informative).</returns>
    public static FailureCategory FromProblemType(string? type)
    {
        var value = (type ?? string.Empty).ToUpperInvariant();
        if (value.Contains("COMPILATION", StringComparison.Ordinal))
        {
            return FailureCategory.Compilation;
        }

        if (value.Contains("TEST", StringComparison.Ordinal))
        {
            return FailureCategory.Test;
        }

        if (value.Contains("TIMEOUT", StringComparison.Ordinal))
        {
            return FailureCategory.Timeout;
        }

        if (value.Contains("DEPEND", StringComparison.Ordinal))
        {
            return FailureCategory.Dependency;
        }

        if (value.Contains("CANCEL", StringComparison.Ordinal))
        {
            return FailureCategory.Cancellation;
        }

        if (value.Contains("FAILED_TO_START", StringComparison.Ordinal) || value.Contains("AGENT", StringComparison.Ordinal) || value.Contains("DISCONNECT", StringComparison.Ordinal))
        {
            return FailureCategory.Infrastructure;
        }

        if (value.Contains("CONFIG", StringComparison.Ordinal) || value.Contains("REQUIREMENT", StringComparison.Ordinal))
        {
            return FailureCategory.Configuration;
        }

        return FailureCategory.Unknown;
    }

    /// <summary>Classifies free text on a best-effort basis.</summary>
    /// <param name="message">Message text.</param>
    /// <returns>Category, or Unknown.</returns>
    public static FailureCategory FromMessage(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return FailureCategory.Unknown;
        }

        if (TimeoutRegex.IsMatch(message))
        {
            return FailureCategory.Timeout;
        }

        if (CancelRegex.IsMatch(message))
        {
            return FailureCategory.Cancellation;
        }

        if (DependencyRegex.IsMatch(message))
        {
            return FailureCategory.Dependency;
        }

        if (InfraRegex.IsMatch(message))
        {
            return FailureCategory.Infrastructure;
        }

        if (ConfigRegex.IsMatch(message))
        {
            return FailureCategory.Configuration;
        }

        if (CompileRegex.IsMatch(message))
        {
            return FailureCategory.Compilation;
        }

        return TestRegex.IsMatch(message) ? FailureCategory.Test : FailureCategory.Unknown;
    }
}
