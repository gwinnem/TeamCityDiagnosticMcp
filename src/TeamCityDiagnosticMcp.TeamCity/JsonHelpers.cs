using System.Globalization;
using System.Text.Json;
using TeamCityDiagnosticMcp.Core;

namespace TeamCityDiagnosticMcp.TeamCity;

/// <summary>Defensive accessors for TeamCity JSON. Only explicitly requested fields are ever read (SEC-019).</summary>
internal static class JsonHelpers
{
    /// <summary>Reads a string property or null.</summary>
    public static string? Str(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    /// <summary>Reads an integer property (number or numeric string) or null.</summary>
    public static long? Long(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    /// <summary>Reads a boolean property or null.</summary>
    public static bool? Bool(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value))
        {
            if (value.ValueKind == JsonValueKind.True)
            {
                return true;
            }

            if (value.ValueKind == JsonValueKind.False)
            {
                return false;
            }
        }

        return null;
    }

    /// <summary>True when an object property exists and is not null.</summary>
    public static bool Has(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;

    /// <summary>Reads an object property or null.</summary>
    public static JsonElement? Obj(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object)
        {
            return value;
        }

        return null;
    }

    /// <summary>Enumerates an array property; empty when missing.</summary>
    public static IEnumerable<JsonElement> Items(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                yield return item;
            }
        }
    }

    /// <summary>Enumerates <c>container.item[]</c> as TeamCity serializes collections.</summary>
    public static IEnumerable<JsonElement> Nested(JsonElement element, string container, string item)
    {
        var inner = Obj(element, container);
        return inner is null ? Enumerable.Empty<JsonElement>() : Items(inner.Value, item);
    }

    /// <summary>Parses a TeamCity timestamp such as <c>20261222T093000+0100</c>.</summary>
    public static DateTimeOffset? Date(JsonElement element, string name)
    {
        var text = Str(element, name);
        if (string.IsNullOrEmpty(text) || text.Length < 20)
        {
            return null;
        }

        var normalized = text.Length == 20 && (text[^5] == '+' || text[^5] == '-')
            ? text[..^2] + ":" + text[^2..]
            : text;
        return DateTimeOffset.TryParseExact(normalized, "yyyyMMdd'T'HHmmsszzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)
            ? value
            : null;
    }

    /// <summary>The exception raised for a response that does not match the expected shape.</summary>
    public static DiagnosticException Malformed() => new(ErrorCode.UpstreamUnavailable, "TeamCity returned a response with an unexpected shape.");

    /// <summary>Reads <c>properties.property[]</c> as masked name/value pairs.</summary>
    public static List<NameValue> Properties(JsonElement element, string container = "properties")
    {
        var list = new List<NameValue>();
        foreach (var property in Nested(element, container, "property"))
        {
            var name = Str(property, "name");
            if (name is null)
            {
                continue;
            }

            var typeRaw = Obj(property, "type") is { } type ? Str(type, "rawValue") : null;
            list.Add(SecretClassifier.Create(name, Str(property, "value"), typeRaw));
        }

        return list;
    }
}
