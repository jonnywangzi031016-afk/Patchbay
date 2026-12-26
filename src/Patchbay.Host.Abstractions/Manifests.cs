namespace Patchbay.Host.Abstractions;

public sealed record PackageFile(string Path, string Sha256, long Size);

public sealed record PublisherInfo(string Id, string Name);

public sealed record AppScope(string Id, string Name);

/// <summary>
/// Declared patch scope of a framework. Summary and Notes are human-readable remarks and must be English.
/// Apps is the machine-checked allowlist every module app id must be a subset of.
/// </summary>
public sealed record FrameworkScope(
    string Summary,
    IReadOnlyList<AppScope> Apps,
    IReadOnlyList<string>? Notes = null);

public sealed record FrameworkRuntime(
    string Kind,
    string? TargetFramework = null,
    string? Assembly = null,
    string? EntryType = null,
    string? Executable = null,
    string? Protocol = null);

public sealed record FrameworkCapabilities(bool Discover, string Rollback, bool Background);

public sealed record FrameworkLimits(long? MaxTargetBytes = null, long? MaxPackageBytes = null);

public sealed record FrameworkManifest(
    string Envelope,
    string Id,
    string DisplayName,
    string Description,
    string Version,
    PublisherInfo Publisher,
    string HostApi,
    FrameworkScope Scope,
    FrameworkRuntime Runtime,
    string Platform,
    IReadOnlyList<string> SupportedTargetPlatforms,
    IReadOnlyList<string> TargetKinds,
    IReadOnlyList<string> ModulePayloadSchemas,
    IReadOnlyList<string> Permissions,
    FrameworkCapabilities Capabilities,
    FrameworkLimits? Limits,
    IReadOnlyList<PackageFile> Files);

public sealed record ModuleRequirements(FrameworkRequirement Framework, string PayloadSchema);

public sealed record FrameworkRequirement(string Id, string Api);

public sealed record ModuleApp(string Id, string Name, IReadOnlyList<string> Builds);

public sealed record RuntimeObservation(string Build, string Note);

public sealed record EvidenceClaim(
    PlanAssurance Plan,
    string Runtime,
    IReadOnlyList<RuntimeObservation>? Observations = null);

public sealed record ModulePayload(string Entry);

/// <summary>
/// Dated software-module snapshot. Id must equal Section (the software slug) + "-" + ReleaseDate formatted as yyyyMMdd.
/// The date is the module version; modules have no independent semantic version.
/// </summary>
public sealed record ModuleManifest(
    string Envelope,
    string Id,
    string Section,
    DateOnly ReleaseDate,
    string DisplayName,
    PublisherInfo Publisher,
    ModuleRequirements Requires,
    IReadOnlyList<string> TargetKinds,
    string TargetPlatform,
    IReadOnlyList<ModuleApp> Apps,
    EvidenceClaim? Evidence,
    ModulePayload Payload,
    IReadOnlyList<PackageFile> Files,
    DateTimeOffset? CreatedUtc = null);

public sealed record ValidationIssue(string Code, string Severity, string Message);

public sealed record ModuleAdmission(
    string FrameworkId,
    string FrameworkVersion,
    string FrameworkApi,
    string PayloadSchema,
    string ModuleContentSha256,
    string PayloadEntrySha256,
    DateTimeOffset ValidatedUtc);
