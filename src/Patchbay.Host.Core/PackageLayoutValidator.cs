using Patchbay.Host.Abstractions;

namespace Patchbay.Host.Core;

/// <summary>
/// Layer B1: directory names are identity. A package must live at the exact path derived from
/// its manifest, so modules of another framework or architecture never enter the wrong namespace.
/// </summary>
public static class PackageLayoutValidator
{
    public static IReadOnlyList<ValidationIssue> ValidateFrameworkDirectory(
        string frameworksRoot,
        string packageDirectory,
        FrameworkManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var issues = new List<ValidationIssue>();
        var segments = GetRelativeSegments(frameworksRoot, packageDirectory, issues);
        if (segments is null)
        {
            return issues;
        }

        if (segments.Length != 3)
        {
            issues.Add(Mismatch($"Framework packages must live at frameworks/<id>/<platform>/<version>/, got '{segments.Length}' path segment(s)."));
            return issues;
        }

        Expect(segments[0], manifest.Id, "framework id", issues);
        Expect(segments[1], manifest.Platform, "framework runtime platform", issues);
        Expect(segments[2], manifest.Version, "framework version", issues);
        return issues;
    }

    public static IReadOnlyList<ValidationIssue> ValidateModuleDirectory(
        string modulesRoot,
        string packageDirectory,
        ModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var issues = new List<ValidationIssue>();
        var segments = GetRelativeSegments(modulesRoot, packageDirectory, issues);
        if (segments is null)
        {
            return issues;
        }

        if (segments.Length != 3)
        {
            issues.Add(Mismatch($"Software modules must live at modules/<frameworkId>/<targetPlatform>/<software-slug>-<yyyyMMdd>/, got '{segments.Length}' path segment(s)."));
            return issues;
        }

        Expect(segments[0], manifest.Requires?.Framework?.Id, "requires.framework.id", issues);
        Expect(segments[1], manifest.TargetPlatform, "targetPlatform", issues);
        Expect(segments[2], manifest.Id, "module id", issues);

        if (!PackagePathRules.TryParseModuleId(manifest.Id, out _, out _))
        {
            issues.Add(Mismatch("Software module id must be '<software-slug>-<yyyyMMdd>'."));
        }

        return issues;
    }

    private static string[]? GetRelativeSegments(string root, string packageDirectory, List<ValidationIssue> issues)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullPackage = Path.GetFullPath(packageDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var relative = Path.GetRelativePath(fullRoot, fullPackage);
        if (relative == "." || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            Path.IsPathRooted(relative))
        {
            issues.Add(Mismatch("Package directory is not inside its store root."));
            return null;
        }

        return relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
    }

    private static void Expect(string actual, string? expected, string what, List<ValidationIssue> issues)
    {
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            issues.Add(Mismatch($"Directory segment '{actual}' does not match manifest {what} '{expected}'."));
        }
    }

    private static ValidationIssue Mismatch(string message) => new(ProblemCodes.PathManifestMismatch, "error", message);
}
