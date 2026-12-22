using System.Text.RegularExpressions;

namespace TeamCityDiagnosticMcp.Core;

/// <summary>Decides whether a TeamCity parameter or property must be masked (SEC-018).</summary>
public static class SecretClassifier
{
    private static readonly Regex SecretName = new(
        @"password|passwd|pwd|secret|token|api[_.\-]?key|access[_.\-]?key|private[_.\-]?key|credential|connectionstring|account[_.\-]?key|\bsas\b|\bkey\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    /// <summary>Returns true if the property must be treated as secret and its value withheld.</summary>
    /// <param name="name">Property name.</param>
    /// <param name="typeRawValue">TeamCity parameter type raw value, if known.</param>
    /// <param name="value">Property value, if known.</param>
    /// <returns>True when secret.</returns>
    public static bool IsSecret(string? name, string? typeRawValue, string? value)
    {
        if (typeRawValue is not null && typeRawValue.StartsWith("password", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (value is not null && (value.Contains("credentialsJSON:", StringComparison.OrdinalIgnoreCase)
            || value.Contains("%secure:", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return name is not null && SecretName.IsMatch(name);
    }

    /// <summary>Creates a <see cref="NameValue"/> that never carries a secret value.</summary>
    /// <param name="name">Property name.</param>
    /// <param name="value">Raw value.</param>
    /// <param name="typeRawValue">Parameter type raw value.</param>
    /// <param name="maxValueChars">Maximum value length retained.</param>
    /// <returns>The masked-or-bounded property.</returns>
    public static NameValue Create(string name, string? value, string? typeRawValue, int maxValueChars = 2000)
    {
        if (IsSecret(name, typeRawValue, value))
        {
            return new NameValue(name, null, true);
        }

        var bounded = value is not null && value.Length > maxValueChars ? value[..maxValueChars] : value;
        return new NameValue(name, bounded, false);
    }
}
