namespace TeamCityDiagnosticMcp.Core;

/// <summary>Input rules of spec section 8. Violations raise INVALID_INPUT.</summary>
public static class InputValidator
{
    /// <summary>Validates an alias (1-100 printable characters).</summary>
    /// <param name="alias">Alias.</param>
    /// <returns>The alias.</returns>
    public static string RequireAlias(string? alias)
    {
        if (string.IsNullOrEmpty(alias) || alias.Length > 100 || alias.Any(char.IsControl))
        {
            throw DiagnosticException.Invalid("alias must be 1-100 printable characters.");
        }

        return alias;
    }

    /// <summary>Validates a positive 64-bit build ID.</summary>
    /// <param name="id">ID.</param>
    /// <param name="name">Parameter name for the message.</param>
    /// <returns>The ID.</returns>
    public static long RequireId(long id, string name)
    {
        if (id <= 0)
        {
            throw DiagnosticException.Invalid($"{name} must be a positive integer.");
        }

        return id;
    }

    /// <summary>Validates an optional branch name (1-255 chars, no locator metacharacters).</summary>
    /// <param name="branch">Branch name.</param>
    /// <returns>The branch or null.</returns>
    public static string? OptionalBranch(string? branch)
    {
        if (branch is null)
        {
            return null;
        }

        if (branch.Length is < 1 or > 255
            || branch.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '(' or ')' or ',' or '\\' or '%')
            || branch.Contains("..", StringComparison.Ordinal))
        {
            throw DiagnosticException.Invalid("branch must be 1-255 characters without whitespace, parentheses, commas, backslashes, '%' or '..'.");
        }

        return branch;
    }

    /// <summary>Resolves the branch selection and rejects conflicting input.</summary>
    /// <param name="branch">Explicit branch.</param>
    /// <param name="allBranches">All-branches opt-in.</param>
    /// <returns>The selector.</returns>
    public static BranchSelector ResolveBranch(string? branch, bool? allBranches)
    {
        var name = OptionalBranch(branch);
        if (allBranches == true && name is not null)
        {
            throw DiagnosticException.Invalid("branch and allBranches=true are mutually exclusive.");
        }

        if (allBranches == true)
        {
            return BranchSelector.AllBranches;
        }

        return name is null ? BranchSelector.DefaultBranch : BranchSelector.Named(name);
    }

    /// <summary>Validates a page size (1-100) or applies the default.</summary>
    /// <param name="requested">Requested size.</param>
    /// <param name="defaultSize">Configured default.</param>
    /// <returns>The size.</returns>
    public static int PageSize(int? requested, int defaultSize)
    {
        var size = requested ?? defaultSize;
        if (size is < 1 or > LimitsOptions.PageSizeHardMax)
        {
            throw DiagnosticException.Invalid($"pageSize must be between 1 and {LimitsOptions.PageSizeHardMax}.");
        }

        return size;
    }

    /// <summary>Validates maxLines (1-500) or applies the configured maximum.</summary>
    /// <param name="requested">Requested count.</param>
    /// <param name="configuredMax">Configured maximum.</param>
    /// <returns>The count.</returns>
    public static int MaxLines(int? requested, int configuredMax)
    {
        var lines = requested ?? configuredMax;
        if (lines < 1 || lines > configuredMax)
        {
            throw DiagnosticException.Invalid($"maxLines must be between 1 and {configuredMax}.");
        }

        return lines;
    }

    /// <summary>Validates maxItems (1-100) or applies a default.</summary>
    /// <param name="requested">Requested count.</param>
    /// <param name="defaultItems">Default.</param>
    /// <returns>The count.</returns>
    public static int MaxItems(int? requested, int defaultItems)
    {
        var items = requested ?? defaultItems;
        if (items is < 1 or > LimitsOptions.PageSizeHardMax)
        {
            throw DiagnosticException.Invalid($"maxItems must be between 1 and {LimitsOptions.PageSizeHardMax}.");
        }

        return items;
    }

    /// <summary>Validates the latest-build mode.</summary>
    /// <param name="mode">any or completed.</param>
    /// <returns>Normalized mode.</returns>
    public static string Mode(string? mode)
    {
        var value = (mode ?? "any").Trim().ToLowerInvariant();
        if (value is not ("any" or "completed"))
        {
            throw DiagnosticException.Invalid("mode must be 'any' or 'completed'.");
        }

        return value;
    }

    /// <summary>Validates a literal log filter (at most 200 printable characters).</summary>
    /// <param name="filter">Filter text.</param>
    /// <returns>The filter or null.</returns>
    public static string? LogFilter(string? filter)
    {
        if (string.IsNullOrEmpty(filter))
        {
            return null;
        }

        if (filter.Length > 200 || filter.Any(char.IsControl))
        {
            throw DiagnosticException.Invalid("filter must be at most 200 printable characters.");
        }

        return filter;
    }

    /// <summary>Parses the 1-based step index used in <c>[Step n/m]</c> log markers.</summary>
    /// <param name="stepId">Step identifier text.</param>
    /// <returns>The index or null.</returns>
    public static int? StepIndex(string? stepId)
    {
        if (string.IsNullOrEmpty(stepId))
        {
            return null;
        }

        if (!int.TryParse(stepId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index) || index < 1 || index > 9999)
        {
            throw DiagnosticException.Invalid("stepId must be a positive step index as shown in [Step n/m] log markers.");
        }

        return index;
    }
}
