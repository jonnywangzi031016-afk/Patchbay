using Patchbay.Host.Abstractions;

namespace Patchbay.Host.Core;

/// <summary>
/// Layer B2 of Binding &amp; Admission: manifest-level compatibility between a selected framework
/// and a candidate module, before any payload is handed to the framework for Validate.
/// </summary>
public static class FrameworkModuleBinder
{
    public static IReadOnlyList<ValidationIssue> Check(FrameworkManifest? framework, ModuleManifest? module)
    {
        var issues = new List<ValidationIssue>();
        if (framework is null || module is null || module.Requires?.Framework is null)
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidManifest, "Framework and module manifests with requires.framework are required for binding."));
            return issues;
        }

        var requirement = module.Requires.Framework;

        if (!string.Equals(requirement.Id, framework.Id, StringComparison.Ordinal))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.IncompatibleFramework,
                $"Module targets framework '{requirement.Id}', not '{framework.Id}'."));
        }

        if (!SemanticVersion.TryParse(framework.Version, out var frameworkVersion))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidFrameworkVersion,
                "Framework version is not valid SemVer: " + framework.Version));
        }
        else if (!SemanticVersionRange.TryParse(requirement.Api, out var range, out var rangeError))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidVersionRange,
                "Module framework API range is invalid: " + rangeError));
        }
        else if (!range!.Satisfies(frameworkVersion!))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.IncompatibleFrameworkApi,
                $"Framework version {framework.Version} does not satisfy module requirement '{requirement.Api}'."));
        }

        if (framework.ModulePayloadSchemas is null || !framework.ModulePayloadSchemas.Contains(module.Requires.PayloadSchema, StringComparer.Ordinal))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.UnknownPayloadSchema,
                "Framework does not support payload schema '" + module.Requires.PayloadSchema + "'."));
        }

        if (framework.SupportedTargetPlatforms is null || !framework.SupportedTargetPlatforms.Contains(module.TargetPlatform, StringComparer.Ordinal))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.IncompatiblePlatform,
                $"Framework does not support target platform '{module.TargetPlatform}'."));
        }

        if (framework.TargetKinds is not null && module.TargetKinds is not null)
        {
            var supportedKinds = new HashSet<string>(framework.TargetKinds, StringComparer.Ordinal);
            foreach (var kind in module.TargetKinds)
            {
                if (!supportedKinds.Contains(kind))
                {
                    issues.Add(ManifestChecks.Error(ProblemCodes.IncompatibleTargetKind,
                        $"Framework does not support target kind '{kind}'."));
                }
            }
        }

        var scopedApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (framework.Scope?.Apps is not null)
        {
            foreach (var app in framework.Scope.Apps)
            {
                if (app is not null && !string.IsNullOrEmpty(app.Id))
                {
                    scopedApps.Add(app.Id);
                }
            }
        }

        if (module.Apps is not null)
        {
            var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in module.Apps)
            {
                if (app is null || string.IsNullOrEmpty(app.Id))
                {
                    continue;
                }

                if (!scopedApps.Contains(app.Id) && reported.Add(app.Id))
                {
                    issues.Add(ManifestChecks.Error(ProblemCodes.OutOfFrameworkScope,
                        $"App '{app.Id}' is not declared in framework scope.apps."));
                }
            }
        }

        return issues;
    }
}
