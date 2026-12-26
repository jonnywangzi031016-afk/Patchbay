using Patchbay.Host.Abstractions;

namespace Patchbay.Host.Core;

internal static class ManifestChecks
{
    public static ValidationIssue Error(string code, string message) => new(code, "error", message);

    public static bool IsMissing(string? value) => string.IsNullOrWhiteSpace(value);

    public static void ValidateFiles(IReadOnlyList<PackageFile>? files, List<ValidationIssue> issues)
    {
        if (files is null || files.Count == 0)
        {
            issues.Add(Error(ProblemCodes.InvalidFileList, "files must list every payload file in the package."));
            return;
        }

        if (files.Count > 100000)
        {
            issues.Add(Error(ProblemCodes.InvalidFileList, "files has too many entries."));
            return;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (file is null)
            {
                issues.Add(Error(ProblemCodes.InvalidFileList, "files contains a null entry."));
                continue;
            }

            if (!PackagePathRules.IsSafePackageRelativePath(file.Path))
            {
                issues.Add(Error(ProblemCodes.InvalidPackagePath, "files[].path is not a safe relative path: " + file.Path));
            }
            else if (PackagePathRules.IsReservedMetadataPath(file.Path))
            {
                issues.Add(Error(ProblemCodes.InvalidFileList, "files[] must not list manifest or signature metadata: " + file.Path));
            }
            else if (!seen.Add(file.Path))
            {
                issues.Add(Error(ProblemCodes.InvalidFileList, "files[] contains a duplicate path: " + file.Path));
            }

            if (!PackagePathRules.IsValidSha256(file.Sha256))
            {
                issues.Add(Error(ProblemCodes.InvalidSha256, "files[].sha256 must be 64 lowercase hexadecimal characters: " + file.Path));
            }

            if (file.Size < 0)
            {
                issues.Add(Error(ProblemCodes.InvalidSize, "files[].size must be non-negative: " + file.Path));
            }
        }
    }

    public static bool ContainsFile(IReadOnlyList<PackageFile>? files, string? path) =>
        files is not null && path is not null &&
        files.Any(file => file is not null && string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Semantic validation of patchbay.framework/1 manifests independent of the file system.</summary>
public static class FrameworkManifestValidator
{
    public static IReadOnlyList<ValidationIssue> Validate(FrameworkManifest? manifest)
    {
        var issues = new List<ValidationIssue>();
        if (manifest is null)
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidManifest, "Framework manifest is null."));
            return issues;
        }

        if (!string.Equals(manifest.Envelope, HostApi.FrameworkEnvelopeV1, StringComparison.Ordinal))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.UnsupportedEnvelope, "envelope must be " + HostApi.FrameworkEnvelopeV1 + "."));
        }

        if (!PackagePathRules.IsValidFrameworkId(manifest.Id))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidFrameworkId, "id is not a valid framework id."));
        }

        if (ManifestChecks.IsMissing(manifest.DisplayName))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.MissingField, "displayName is required."));
        }

        if (!string.IsNullOrEmpty(manifest.Description) && !EnglishRemark.IsEnglish(manifest.Description))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.NoteLanguageNotEnglish, "description must be English (ASCII remarks only)."));
        }

        if (!SemanticVersion.TryParse(manifest.Version, out _))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidVersion, "version must be SemVer 2.0.0."));
        }

        if (manifest.Publisher is null || ManifestChecks.IsMissing(manifest.Publisher.Id) || ManifestChecks.IsMissing(manifest.Publisher.Name))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.MissingField, "publisher.id and publisher.name are required."));
        }

        if (!SemanticVersionRange.TryParse(manifest.HostApi, out _, out var rangeError))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidVersionRange, "hostApi: " + rangeError));
        }

        ValidateScope(manifest.Scope, issues);

        if (!PackagePathRules.IsValidFrameworkPlatform(manifest.Platform))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidPlatform, "platform must be win-x64, win-x86 or win-arm64."));
        }

        ValidateStringSet(manifest.SupportedTargetPlatforms, "supportedTargetPlatforms", PackagePathRules.IsValidTargetPlatform, ProblemCodes.InvalidTargetPlatform, issues);
        ValidateStringSet(manifest.TargetKinds, "targetKinds", PackagePathRules.IsValidTargetKind, ProblemCodes.InvalidTargetKind, issues);
        ValidateStringSet(manifest.ModulePayloadSchemas, "modulePayloadSchemas", PackagePathRules.IsValidPayloadSchema, ProblemCodes.InvalidPayloadSchema, issues);

        if (manifest.Permissions is null)
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.MissingField, "permissions is required (it may be an empty array)."));
        }
        else
        {
            var seenPermissions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var permission in manifest.Permissions)
            {
                if (!PackagePathRules.IsValidPermission(permission))
                {
                    issues.Add(ManifestChecks.Error(ProblemCodes.InvalidPermission, "Unknown permission: " + permission));
                }
                else if (!seenPermissions.Add(permission))
                {
                    issues.Add(ManifestChecks.Error(ProblemCodes.InvalidPermission, "Duplicate permission: " + permission));
                }
            }
        }

        ValidateRuntime(manifest.Runtime, manifest.Files, issues);

        if (manifest.Capabilities is null)
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidCapabilities, "capabilities is required."));
        }
        else if (manifest.Capabilities.Rollback is not ("none" or "host" or "self"))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidCapabilities, "capabilities.rollback must be none, host or self."));
        }

        if (manifest.Limits is not null &&
            ((manifest.Limits.MaxTargetBytes is <= 0) || (manifest.Limits.MaxPackageBytes is <= 0)))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidLimits, "limits values must be positive when present."));
        }

        ManifestChecks.ValidateFiles(manifest.Files, issues);
        if (manifest.Limits?.MaxPackageBytes is { } maxPackageBytes && manifest.Files is not null)
        {
            var total = 0L;
            foreach (var file in manifest.Files)
            {
                if (file?.Size > 0)
                {
                    total = total > long.MaxValue - file.Size ? long.MaxValue : total + file.Size;
                }
            }

            if (total > maxPackageBytes)
            {
                issues.Add(ManifestChecks.Error(ProblemCodes.InvalidLimits, "Sum of files[].size exceeds limits.maxPackageBytes."));
            }
        }

        return issues;
    }

    private static void ValidateScope(FrameworkScope? scope, List<ValidationIssue> issues)
    {
        if (scope is null)
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.MissingField, "scope is required."));
            return;
        }

        if (ManifestChecks.IsMissing(scope.Summary))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.MissingField, "scope.summary is required."));
        }
        else if (!EnglishRemark.IsEnglish(scope.Summary))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.NoteLanguageNotEnglish, "scope.summary must be English."));
        }

        if (scope.Apps is null || scope.Apps.Count == 0)
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.EmptyAppScope, "scope.apps must not be empty; wildcard scopes are not allowed in v1."));
        }
        else
        {
            var seenApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in scope.Apps)
            {
                if (app is null || !PackagePathRules.IsValidAppId(app.Id) || ManifestChecks.IsMissing(app.Name))
                {
                    issues.Add(ManifestChecks.Error(ProblemCodes.InvalidAppScope, "scope.apps entries require a valid id and a non-empty name."));
                    continue;
                }

                if (!seenApps.Add(app.Id))
                {
                    issues.Add(ManifestChecks.Error(ProblemCodes.DuplicateAppScope, "Duplicate scope app id: " + app.Id));
                }
            }
        }

        if (scope.Notes is not null)
        {
            foreach (var note in scope.Notes)
            {
                if (!EnglishRemark.IsEnglish(note))
                {
                    issues.Add(ManifestChecks.Error(ProblemCodes.NoteLanguageNotEnglish, "scope.notes entries must be English."));
                }
            }
        }
    }

    private static void ValidateRuntime(FrameworkRuntime? runtime, IReadOnlyList<PackageFile>? files, List<ValidationIssue> issues)
    {
        if (runtime is null)
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidRuntime, "runtime is required."));
            return;
        }

        if (runtime.Kind == HostApi.DotNetRuntimeKind)
        {
            if (ManifestChecks.IsMissing(runtime.TargetFramework) || ManifestChecks.IsMissing(runtime.EntryType) ||
                !PackagePathRules.IsSafePackageRelativePath(runtime.Assembly))
            {
                issues.Add(ManifestChecks.Error(ProblemCodes.InvalidRuntime, "dotnet runtime requires targetFramework, entryType and a safe relative assembly path."));
            }
            else if (!ManifestChecks.ContainsFile(files, runtime.Assembly))
            {
                issues.Add(ManifestChecks.Error(ProblemCodes.InvalidRuntime, "runtime.assembly must be listed in files[]."));
            }
        }
        else if (runtime.Kind == HostApi.ProcessRuntimeKind)
        {
            if (ManifestChecks.IsMissing(runtime.Protocol) || !PackagePathRules.IsSafePackageRelativePath(runtime.Executable))
            {
                issues.Add(ManifestChecks.Error(ProblemCodes.InvalidRuntime, "process runtime requires protocol and a safe relative executable path."));
            }
            else if (!ManifestChecks.ContainsFile(files, runtime.Executable))
            {
                issues.Add(ManifestChecks.Error(ProblemCodes.InvalidRuntime, "runtime.executable must be listed in files[]."));
            }
        }
        else
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidRuntime, "runtime.kind must be dotnet or process."));
        }
    }

    internal static void ValidateStringSet(
        IReadOnlyList<string>? values,
        string field,
        Func<string?, bool> isValid,
        string invalidCode,
        List<ValidationIssue> issues)
    {
        if (values is null || values.Count == 0)
        {
            issues.Add(ManifestChecks.Error(invalidCode, field + " must be a non-empty array."));
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            if (!isValid(value))
            {
                issues.Add(ManifestChecks.Error(invalidCode, field + " contains an invalid value: " + value));
            }
            else if (!seen.Add(value!))
            {
                issues.Add(ManifestChecks.Error(invalidCode, field + " contains a duplicate value: " + value));
            }
        }
    }
}

/// <summary>Semantic validation of patchbay.module/1 envelopes independent of file system and framework.</summary>
public static class ModuleManifestValidator
{
    public static IReadOnlyList<ValidationIssue> Validate(ModuleManifest? manifest)
    {
        var issues = new List<ValidationIssue>();
        if (manifest is null)
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidManifest, "Module manifest is null."));
            return issues;
        }

        if (!string.Equals(manifest.Envelope, HostApi.ModuleEnvelopeV1, StringComparison.Ordinal))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.UnsupportedEnvelope, "envelope must be " + HostApi.ModuleEnvelopeV1 + "."));
        }

        if (!PackagePathRules.IsValidSection(manifest.Section))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidSection, "section must be a lowercase ASCII software slug."));
        }

        if (manifest.ReleaseDate == default)
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidReleaseDate, "releaseDate is required."));
        }

        if (!PackagePathRules.IsValidModuleIdFor(manifest.Id, manifest.Section, manifest.ReleaseDate))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidModuleId, "id must equal <software-slug>-<yyyyMMdd> using releaseDate."));
        }

        if (ManifestChecks.IsMissing(manifest.DisplayName))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.MissingField, "displayName is required."));
        }

        if (manifest.Publisher is null || ManifestChecks.IsMissing(manifest.Publisher.Id) || ManifestChecks.IsMissing(manifest.Publisher.Name))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.MissingField, "publisher.id and publisher.name are required."));
        }

        ValidateRequirements(manifest.Requires, issues);
        FrameworkManifestValidator.ValidateStringSet(manifest.TargetKinds, "targetKinds", PackagePathRules.IsValidTargetKind, ProblemCodes.InvalidTargetKind, issues);

        if (!PackagePathRules.IsValidTargetPlatform(manifest.TargetPlatform))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidTargetPlatform, "targetPlatform must be win-x64, win-x86, win-arm64 or any."));
        }

        ValidateApps(manifest.Apps, issues);
        ValidateEvidence(manifest.Evidence, issues);
        ValidatePayload(manifest.Payload, manifest.Files, issues);
        ManifestChecks.ValidateFiles(manifest.Files, issues);
        return issues;
    }

    private static void ValidateRequirements(ModuleRequirements? requirements, List<ValidationIssue> issues)
    {
        if (requirements is null || requirements.Framework is null)
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.MissingField, "requires.framework is required."));
            return;
        }

        if (!PackagePathRules.IsValidFrameworkId(requirements.Framework.Id))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidFrameworkId, "requires.framework.id is not a valid framework id."));
        }

        if (!SemanticVersionRange.TryParse(requirements.Framework.Api, out _, out var error))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidVersionRange, "requires.framework.api: " + error));
        }

        if (!PackagePathRules.IsValidPayloadSchema(requirements.PayloadSchema))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidPayloadSchema, "requires.payloadSchema is not a valid schema identifier."));
        }
    }

    private static void ValidateApps(IReadOnlyList<ModuleApp>? apps, List<ValidationIssue> issues)
    {
        if (apps is null || apps.Count == 0)
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.EmptyModuleApps, "apps must be a non-empty array."));
            return;
        }

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in apps)
        {
            if (app is null || !PackagePathRules.IsValidAppId(app.Id) || ManifestChecks.IsMissing(app.Name))
            {
                issues.Add(ManifestChecks.Error(ProblemCodes.InvalidModuleApp, "apps entries require a valid id and a non-empty name."));
                continue;
            }

            if (!seenIds.Add(app.Id))
            {
                issues.Add(ManifestChecks.Error(ProblemCodes.DuplicateModuleApp, "Duplicate module app id: " + app.Id));
            }

            if (app.Builds is null)
            {
                issues.Add(ManifestChecks.Error(ProblemCodes.InvalidModuleApp, "apps[].builds must be an array for " + app.Id + "."));
                continue;
            }

            var seenBuilds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var build in app.Builds)
            {
                if (ManifestChecks.IsMissing(build) || !seenBuilds.Add(build))
                {
                    issues.Add(ManifestChecks.Error(ProblemCodes.InvalidModuleApp, "apps[].builds contains an empty or duplicate build for " + app.Id + "."));
                }
            }
        }
    }

    private static void ValidateEvidence(EvidenceClaim? evidence, List<ValidationIssue> issues)
    {
        if (evidence is null)
        {
            return;
        }

        if (evidence.Runtime is not ("observed" or "unverified"))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidEvidence, "evidence.runtime must be observed or unverified."));
        }

        if (evidence.Observations is null)
        {
            return;
        }

        foreach (var observation in evidence.Observations)
        {
            if (observation is null || ManifestChecks.IsMissing(observation.Build))
            {
                issues.Add(ManifestChecks.Error(ProblemCodes.InvalidEvidence, "evidence.observations[].build is required."));
                continue;
            }

            if (!EnglishRemark.IsEnglish(observation.Note))
            {
                issues.Add(ManifestChecks.Error(ProblemCodes.NoteLanguageNotEnglish, "evidence.observations[].note must be English."));
            }
        }
    }

    private static void ValidatePayload(ModulePayload? payload, IReadOnlyList<PackageFile>? files, List<ValidationIssue> issues)
    {
        if (payload is null || !PackagePathRules.IsSafePackageRelativePath(payload.Entry))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidPayloadEntry, "payload.entry must be a safe relative path."));
            return;
        }

        if (!ManifestChecks.ContainsFile(files, payload.Entry))
        {
            issues.Add(ManifestChecks.Error(ProblemCodes.InvalidPayloadEntry, "payload.entry must be listed in files[]."));
        }
    }
}
