using System.Text.Json;

namespace Patchbay.Host.Abstractions;

/// <summary>Core interface every Patchbay framework implements.</summary>
public interface IFramework
{
    /// <summary>Parsed by the host from framework.json; the implementation must match the packaged manifest.</summary>
    FrameworkManifest Manifest { get; }

    /// <summary>Pure function: verify the module payload belongs to this framework and its schema is supported. No side effects.</summary>
    ModuleValidation Validate(ModulePackage module);

    /// <summary>
    /// Read-only analysis: locate targets, compute intended changes and return a plan. Must not modify targets or system state.
    /// Target fingerprints go into plan.Targets; Apply uses them to detect changes made before confirmation.
    /// </summary>
    ExecutionPlan Plan(ExecutionRequest request, CancellationToken ct);

    /// <summary>
    /// Execute a confirmed plan. Must re-check target fingerprints itself. File-based changes should use host.Files
    /// unless the framework declares rollback=self and provides equivalent transactions and backups.
    /// </summary>
    Task<ExecutionResult> ApplyAsync(ExecutionPlan plan, IHostSession host, CancellationToken ct);
}

/// <summary>Optional capability: implement when capabilities.discover == true.</summary>
public interface IDiscoverableFramework
{
    IReadOnlyList<DiscoveredTarget> Discover(DiscoveryRequest request, CancellationToken ct);
}

/// <summary>Optional capability: implement when capabilities.rollback == "self".</summary>
public interface IRollbackFramework
{
    Task<RollbackResult> RollbackAsync(RunReceipt receipt, IHostSession host, CancellationToken ct);
}

public enum PlanAssurance
{
    Exact,
    Structural,
}

public enum RiskLevel
{
    Low,
    Medium,
    High,
}

public enum ExecutionStatus
{
    Completed,
    AlreadyApplied,
    NothingToDo,
    Failed,
    Cancelled,
}

public enum TrustLevel
{
    Untrusted,
    LocalUnsigned,
    CommunitySigned,
    FirstParty,
}

public sealed record TrustAssessment(TrustLevel Level, IReadOnlyList<string> ValidSignerKeyIds, string Detail);

/// <summary>Verified module package handle. RootPath is the read-only package directory.</summary>
public sealed record ModulePackage(
    string RootPath,
    ModuleManifest Manifest,
    TrustAssessment Trust,
    string ContentSha256,
    ModuleAdmission? Admission = null);

/// <summary>Module validation result. Issues use stable codes, e.g. PAYLOAD_SCHEMA_UNSUPPORTED.</summary>
public sealed record ModuleValidation(
    bool IsValid,
    IReadOnlyList<ValidationIssue> Issues,
    ModuleAdmission? Admission = null);

/// <summary>Target reference. Locator is an absolute path for file.* kinds; other kinds are framework-defined.</summary>
public sealed record TargetRef(string Kind, string Locator, IReadOnlyDictionary<string, string>? Attributes = null);

public sealed record DiscoveryRequest(
    ModulePackage Module,
    IReadOnlyList<string> Roots,
    bool IncludeAuxiliaryTargets,
    IReadOnlyDictionary<string, string> Options);

public sealed record DiscoveredTarget(
    TargetRef Target,
    string DisplayName,
    string? AppVersion,
    string StatusCode,
    string Detail,
    bool Eligible,
    string? EvidenceLabel = null)
{
    /// <summary>Content fingerprint observed by the framework; kept as an init property to preserve binary compatibility.</summary>
    public string? Fingerprint { get; init; }

    /// <summary>Application id from the module manifest that this target belongs to, when known.</summary>
    public string? AppId { get; init; }
}

public sealed record ExecutionRequest(
    ModulePackage Module,
    IReadOnlyList<TargetRef> Targets,
    IReadOnlyDictionary<string, string> Options,
    bool DryRun);

public sealed record TargetBinding(TargetRef Target, string Fingerprint, long? Length = null);

public sealed record PlanStep(
    string Kind,
    string Description,
    string? Target = null,
    string? Rule = null,
    long? Offset = null,
    int ChangedBytes = 0);

public sealed record ExecutionPlan(
    string PlanId,
    string Summary,
    PlanAssurance Assurance,
    RiskLevel Risk,
    IReadOnlyList<TargetBinding> Targets,
    IReadOnlyList<PlanStep> Steps,
    JsonElement FrameworkState);

public sealed record TargetOutcome(
    TargetRef Target,
    string BeforeFingerprint,
    string? AfterFingerprint,
    string StatusCode,
    string Detail);

public sealed record ExecutionResult(
    ExecutionStatus Status,
    string Summary,
    PlanAssurance AssuranceObserved,
    IReadOnlyList<TargetOutcome> Targets,
    string? RollbackToken = null,
    IReadOnlyList<CommitReceipt>? FileCommits = null);

public sealed record RollbackResult(bool Succeeded, string Summary);
