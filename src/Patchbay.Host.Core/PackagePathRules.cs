using System.Globalization;
using System.Text.RegularExpressions;
using Patchbay.Host.Abstractions;

namespace Patchbay.Host.Core;

/// <summary>Naming, path and token rules from the Patchbay architecture contract.</summary>
public static class PackagePathRules
{
    private static readonly Regex FrameworkIdPattern = new(
        @"^[a-z0-9]+(?:\.[a-z0-9-]+)*$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly Regex AppIdPattern = new(
        @"^[a-z0-9]+(?:[.-][a-z0-9-]+)*$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // A "section" is a software slug (for example photoshop, after-effects or
    // creative-cloud). Software modules are classified by software name.
    private static readonly Regex SectionPattern = new(
        @"^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly Regex ModuleIdPattern = new(
        @"^(?<section>[a-z0-9]+(?:-[a-z0-9]+)*)-(?<date>[0-9]{8})$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly Regex ReleaseDatePattern = new(
        @"^[0-9]{4}-[0-9]{2}-[0-9]{2}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly Regex CompactDatePattern = new(
        @"^[0-9]{8}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly Regex TargetKindPattern = new(
        @"^[a-z][a-z0-9-]*(?:\.[a-z0-9-]+)*$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly Regex PayloadSchemaPattern = new(
        @"^[a-z0-9][a-z0-9._-]*/[1-9][0-9]*$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly HashSet<string> FrameworkPlatformSet = new(HostApi.FrameworkPlatforms, StringComparer.Ordinal);
    private static readonly HashSet<string> TargetPlatformSet = new(HostApi.TargetPlatforms, StringComparer.Ordinal);

    private static readonly HashSet<string> PermissionSet = new(StringComparer.Ordinal)
    {
        "target.read",
        "target.modify",
        "process.inspect",
        "process.inject",
        "network.intercept",
        "system.settings",
        "service.control",
        "elevation.admin",
    };

    public static bool IsValidFrameworkId(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 128 && FrameworkIdPattern.IsMatch(value);

    public static bool IsValidAppId(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 128 && AppIdPattern.IsMatch(value);

    public static bool IsValidSection(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 64 && SectionPattern.IsMatch(value);

    public static bool IsValidFrameworkPlatform(string? value) => value is not null && FrameworkPlatformSet.Contains(value);

    public static bool IsValidTargetPlatform(string? value) => value is not null && TargetPlatformSet.Contains(value);

    public static bool IsValidPermission(string? value) => value is not null && PermissionSet.Contains(value);

    public static bool IsValidTargetKind(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 64 && TargetKindPattern.IsMatch(value);

    public static bool IsValidPayloadSchema(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 128 && PayloadSchemaPattern.IsMatch(value);

    public static bool IsValidSha256(string? value)
    {
        if (value is null || value.Length != 64)
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (ch is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Release date in ISO form YYYY-MM-DD; must be a real calendar date.</summary>
    public static bool TryParseReleaseDate(string? value, out DateOnly date)
    {
        date = default;
        if (value is null || !ReleaseDatePattern.IsMatch(value))
        {
            return false;
        }

        return DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    /// <summary>Compact eight-digit date used inside module ids.</summary>
    public static bool TryParseCompactDate(string? value, out DateOnly date)
    {
        date = default;
        if (value is null || !CompactDatePattern.IsMatch(value))
        {
            return false;
        }

        return DateOnly.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    /// <summary>Builds "&lt;software-slug&gt;-&lt;yyyyMMdd&gt;", the software-module id shape.</summary>
    public static string BuildModuleId(string section, DateOnly releaseDate)
    {
        if (!IsValidSection(section))
        {
            throw new ArgumentException("Invalid software slug: " + section, nameof(section));
        }

        return section + "-" + releaseDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
    }

    public static bool TryParseModuleId(string? id, out string? section, out DateOnly releaseDate)
    {
        section = null;
        releaseDate = default;
        if (string.IsNullOrEmpty(id) || id.Length > 96)
        {
            return false;
        }

        var match = ModuleIdPattern.Match(id);
        if (!match.Success || !TryParseCompactDate(match.Groups["date"].Value, out releaseDate))
        {
            return false;
        }

        section = match.Groups["section"].Value;
        return true;
    }

    public static bool IsValidModuleIdFor(string? id, string? section, DateOnly releaseDate) =>
        id is not null && IsValidSection(section) && TryParseModuleId(id, out var parsedSection, out var parsedDate) &&
        string.Equals(parsedSection, section, StringComparison.Ordinal) && parsedDate == releaseDate;

    /// <summary>Relative package file paths use '/' only and may not escape the package root.</summary>
    public static bool IsSafePackageRelativePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 512 || path[0] == '/' || path[^1] == '/')
        {
            return false;
        }

        foreach (var ch in path)
        {
            if (ch is < ' ' or ':' or '*' or '?' or '"' or '<' or '>' or '|' or '\\')
            {
                return false;
            }
        }

        foreach (var segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or ".." || segment.EndsWith(' ') || segment.EndsWith('.'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Manifest and detached-signature paths are implicit and must not be listed in files[].</summary>
    public static bool IsReservedMetadataPath(string? path) =>
        path is not null && (string.Equals(path, "framework.json", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, "module.json", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("META-INF/signatures/", StringComparison.OrdinalIgnoreCase));
}
