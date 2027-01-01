using System;
using System.Text.RegularExpressions;

namespace DevOpsToolsInstaller.Helpers;

/// <summary>
/// Compares the loosely formatted version strings vendors report
/// ("v1.2.3", "go1.25.6", "2.56.1.windows.2", "7.6.11.0").
/// </summary>
public static partial class VersionComparer
{
    /// <summary>
    /// Compares two versions numerically. Missing trailing components count as
    /// zero, so "7.6.11" and the registry's "7.6.11.0" are the same version.
    /// Returns false when either side holds no recognizable version.
    /// </summary>
    public static bool TryCompare(string? left, string? right, out int result)
    {
        result = 0;
        if (!TryParse(left, out var l) || !TryParse(right, out var r)) return false;
        result = l.CompareTo(r);
        return true;
    }

    private static bool TryParse(string? value, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(value)) return false;

        // Git for Windows tags releases "2.56.1.windows.2" but registers itself
        // with Windows as "2.56.1.2".
        var normalized = value.Trim().Replace(".windows.", ".", StringComparison.OrdinalIgnoreCase);

        var match = VersionPattern().Match(normalized);
        if (!match.Success) return false;

        var parts = match.Value.Split('.');
        var numbers = new int[4];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out numbers[i])) return false;
        }

        version = new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
        return true;
    }

    [GeneratedRegex(@"(?<![\d.])\d+(?:\.\d+){1,3}(?!\d)")]
    private static partial Regex VersionPattern();
}
