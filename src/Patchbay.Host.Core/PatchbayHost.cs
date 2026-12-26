using System.Runtime.InteropServices;
using System.Text.Json;
using Patchbay.Host.Abstractions;

namespace Patchbay.Host.Core;

public sealed record HostOptions
{
    public string DataDirectory { get; init; } = DefaultDataDirectory();

    public bool AllowUnsignedDev { get; init; }

    public string? WorkerAssemblyPath { get; init; }

    public static string DefaultDataDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Patchbay", "data");
}

public sealed record InstalledFrameworkInfo(FrameworkPackage? Package, string Directory, string? Error);

public sealed record ModuleProbeResult(
    string ModuleId,
    ModulePackage? Package,
    ModuleAdmission? Admission,
    IReadOnlyList<ValidationIssue> Issues,
    bool Admitted,
    string Status,
    string Detail);

public sealed record HostRunOutcome(
    FrameworkPackage Framework,
    ModulePackage Module,
    ExecutionPlan Plan,
    ExecutionResult? Result,
    RunReceipt? Receipt,
    string? RunId);

public sealed record RollbackOutcome(int RestoredFiles, string Summary);

/// <summary>
/// High-level Patchbay host service used by the CLI and desktop shell. Implements framework/module
/// installation, strict per-framework scanning, admission through a worker process, plan/run and receipts.
/// </summary>
public sealed class PatchbayHost
{
    public PatchbayHost(HostOptions options)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        DataDirectory = Path.GetFullPath(Options.DataDirectory);
        FrameworksRoot = Path.Combine(DataDirectory, "frameworks");
        ModulesRoot = Path.Combine(DataDirectory, "modules");
        ReceiptsRoot = Path.Combine(DataDirectory, "receipts");
        RunsRoot = Path.Combine(DataDirectory, "runs");
        Directory.CreateDirectory(FrameworksRoot);
        Directory.CreateDirectory(ModulesRoot);
        Directory.CreateDirectory(ReceiptsRoot);
        Directory.CreateDirectory(RunsRoot);
        Trust = TrustStore.Load(DataDirectory);
        Preferences = new ModuleAppPreferences(DataDirectory);
        Ui = new UiPreferences(DataDirectory);
    }

    public HostOptions Options { get; }

    public string DataDirectory { get; }

    public string FrameworksRoot { get; }

    public string ModulesRoot { get; }

    public string ReceiptsRoot { get; }

    public string RunsRoot { get; }

    public TrustStore Trust { get; }

    public ModuleAppPreferences Preferences { get; }

    public UiPreferences Ui { get; }

    public static string HostVersion => typeof(PatchbayHost).Assembly.GetName().Version?.ToString(3) ?? "0.2.0";

    public static string CurrentRuntimePlatform
    {
        get
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("Patchbay Host supports Windows.");
            }

            return RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "win-x64",
                Architecture.X86 => "win-x86",
                Architecture.Arm64 => "win-arm64",
                _ => throw new PlatformNotSupportedException("Unsupported process architecture: " + RuntimeInformation.ProcessArchitecture),
            };
        }
    }

    public IReadOnlyList<InstalledFrameworkInfo> GetFrameworks()
    {
        var result = new List<InstalledFrameworkInfo>();
        if (!Directory.Exists(FrameworksRoot))
        {
            return result;
        }

        foreach (var idDirectory in Directory.EnumerateDirectories(FrameworksRoot).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            var id = Path.GetFileName(idDirectory);
            if (id.StartsWith('.'))
            {
                continue;
            }

            foreach (var platformDirectory in Directory.EnumerateDirectories(idDirectory).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var versionDirectory in Directory.EnumerateDirectories(platformDirectory).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    if (Path.GetFileName(versionDirectory).StartsWith('.'))
                    {
                        continue;
                    }

                    try
                    {
                        var package = PackageVerifier.LoadInstalledFramework(FrameworksRoot, versionDirectory, Trust, Options.AllowUnsignedDev);
                        result.Add(new InstalledFrameworkInfo(package, package.RootPath, null));
                    }
                    catch (Exception exception) when (exception is PackageVerificationException or IOException or UnauthorizedAccessException or TrustStoreException)
                    {
                        result.Add(new InstalledFrameworkInfo(null, versionDirectory, exception.Message));
                    }
                }
            }
        }

        return result;
    }

    public FrameworkPackage? GetFramework(string frameworkId, string? version = null, string? runtimePlatform = null)
    {
        if (!PackagePathRules.IsValidFrameworkId(frameworkId))
        {
            throw new ArgumentException("Invalid framework id: " + frameworkId, nameof(frameworkId));
        }

        var platform = runtimePlatform ?? CurrentRuntimePlatform;
        var candidates = new List<FrameworkPackage>();
        foreach (var info in GetFrameworks())
        {
            var package = info.Package;
            if (package is null || !string.Equals(package.Manifest.Id, frameworkId, StringComparison.Ordinal) ||
                !string.Equals(package.Manifest.Platform, platform, StringComparison.Ordinal))
            {
                continue;
            }

            if (version is not null && !string.Equals(package.Manifest.Version, version, StringComparison.Ordinal))
            {
                continue;
            }

            candidates.Add(package);
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        var best = candidates[0];
        var bestVersion = SemanticVersion.TryParse(best.Manifest.Version, out var parsedBest) ? parsedBest : null;
        foreach (var candidate in candidates.Skip(1))
        {
            var candidateVersion = SemanticVersion.TryParse(candidate.Manifest.Version, out var parsed) ? parsed : null;
            if (candidateVersion is not null && (bestVersion is null || candidateVersion.CompareTo(bestVersion) > 0))
            {
                best = candidate;
                bestVersion = candidateVersion;
            }
        }

        return best;
    }

    public FrameworkPackage InstallFramework(string sourceDirectoryOrArchive)
    {
        if (File.Exists(sourceDirectoryOrArchive))
        {
            using var extracted = PackageArchive.Extract(sourceDirectoryOrArchive, "framework.json", PackageArchive.FrameworkExtension);
            return InstallFramework(extracted.RootPath);
        }

        var sourceDirectory = sourceDirectoryOrArchive;
        var source = PackageVerifier.LoadFrameworkPackage(sourceDirectory, Trust, Options.AllowUnsignedDev);
        var target = Path.Combine(FrameworksRoot, source.Manifest.Id, source.Manifest.Platform, source.Manifest.Version);
        if (!Directory.Exists(target))
        {
            CopyPackageDirectory(source.RootPath, target, FrameworksRoot);
        }

        return PackageVerifier.LoadInstalledFramework(FrameworksRoot, target, Trust, Options.AllowUnsignedDev);
    }

    public ModulePackage InstallModule(string sourceDirectoryOrArchive)
    {
        if (File.Exists(sourceDirectoryOrArchive))
        {
            using var extracted = PackageArchive.Extract(sourceDirectoryOrArchive, "module.json", PackageArchive.ModuleExtension);
            return InstallModule(extracted.RootPath);
        }

        var sourceDirectory = sourceDirectoryOrArchive;
        var source = PackageVerifier.LoadModulePackage(sourceDirectory, Trust, Options.AllowUnsignedDev);
        var target = Path.Combine(ModulesRoot, source.Manifest.Requires.Framework.Id, source.Manifest.TargetPlatform, source.Manifest.Id);
        if (!Directory.Exists(target))
        {
            CopyPackageDirectory(source.RootPath, target, ModulesRoot);
        }

        return PackageVerifier.LoadInstalledModule(ModulesRoot, target, Trust, Options.AllowUnsignedDev);
    }

    /// <summary>
    /// Installs a batch of independently selected module packages. Each item is validated and installed
    /// in order; an invalid or failed item is reported in its outcome and does not roll back other items.
    /// </summary>
    public IReadOnlyList<ModuleInstallOutcome> InstallModules(IEnumerable<string> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var outcomes = new List<ModuleInstallOutcome>();
        foreach (var source in sources)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                outcomes.Add(new ModuleInstallOutcome(source ?? string.Empty, null, "The selected module source path is empty."));
                continue;
            }

            try
            {
                var normalized = source;
                if (File.Exists(source) && string.Equals(Path.GetFileName(source), "module.json", StringComparison.OrdinalIgnoreCase))
                {
                    normalized = Path.GetDirectoryName(Path.GetFullPath(source))
                        ?? throw new InvalidOperationException("The selected module manifest has no parent directory.");
                }

                outcomes.Add(new ModuleInstallOutcome(source, InstallModule(normalized), null));
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or TrustStoreException or FrameworkRejectedException or ArgumentException)
            {
                outcomes.Add(new ModuleInstallOutcome(source, null, exception.Message));
            }
        }

        return outcomes;
    }

    public int RemoveFramework(string frameworkId, string? version = null, string? runtimePlatform = null)
    {
        if (!PackagePathRules.IsValidFrameworkId(frameworkId))
        {
            throw new ArgumentException("Invalid framework id.", nameof(frameworkId));
        }

        var removed = 0;
        foreach (var info in GetFrameworks())
        {
            var package = info.Package;
            if (package is null || !string.Equals(package.Manifest.Id, frameworkId, StringComparison.Ordinal))
            {
                continue;
            }

            if (version is not null && !string.Equals(package.Manifest.Version, version, StringComparison.Ordinal))
            {
                continue;
            }

            if (runtimePlatform is not null && !string.Equals(package.Manifest.Platform, runtimePlatform, StringComparison.Ordinal))
            {
                continue;
            }

            FileSafety.RejectLinks(info.Directory);
            Directory.Delete(info.Directory, recursive: true);
            removed++;
        }

        if (removed > 0)
        {
            Preferences.ClearFramework(frameworkId);
        }

        return removed;
    }

    public int RemoveModule(string moduleId, string? frameworkId = null, string? targetPlatform = null)
    {
        if (string.IsNullOrWhiteSpace(moduleId) || moduleId.IndexOfAny(['/', '\\', ':']) >= 0 || moduleId is "." or "..")
        {
            throw new ArgumentException("Invalid module id.", nameof(moduleId));
        }

        if (!Directory.Exists(ModulesRoot))
        {
            return 0;
        }

        var removed = 0;
        foreach (var frameworkDirectory in Directory.EnumerateDirectories(ModulesRoot))
        {
            var currentFramework = Path.GetFileName(frameworkDirectory);
            if (frameworkId is not null && !string.Equals(currentFramework, frameworkId, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var platformDirectory in Directory.EnumerateDirectories(frameworkDirectory))
            {
                if (targetPlatform is not null && !string.Equals(Path.GetFileName(platformDirectory), targetPlatform, StringComparison.Ordinal))
                {
                    continue;
                }

                var candidate = Path.Combine(platformDirectory, moduleId);
                if (Directory.Exists(candidate))
                {
                    FileSafety.RejectLinks(candidate);
                    Directory.Delete(candidate, recursive: true);
                    removed++;
                }
            }
        }

        if (removed > 0)
        {
            Preferences.ClearModule(moduleId, frameworkId, targetPlatform);
        }

        return removed;
    }

    public async Task<IReadOnlyList<ModuleProbeResult>> ProbeModulesAsync(
        FrameworkPackage framework,
        string? targetPlatform = null,
        string? section = null,
        DateOnly? since = null,
        bool admit = true,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(framework);
        var results = new List<ModuleProbeResult>();
        var platforms = new List<string>();
        if (targetPlatform is not null)
        {
            if (!framework.Manifest.SupportedTargetPlatforms.Contains(targetPlatform, StringComparer.Ordinal))
            {
                throw new ArgumentException($"Framework '{framework.Manifest.Id}' does not support target platform '{targetPlatform}'.", nameof(targetPlatform));
            }

            platforms.Add(targetPlatform);
        }
        else
        {
            platforms.AddRange(framework.Manifest.SupportedTargetPlatforms);
        }

        FrameworkWorkerClient? worker = null;
        try
        {
            foreach (var platform in platforms)
            {
                ct.ThrowIfCancellationRequested();
                var platformDirectory = Path.Combine(ModulesRoot, framework.Manifest.Id, platform);
                if (!Directory.Exists(platformDirectory))
                {
                    continue;
                }

                foreach (var moduleDirectory in Directory.EnumerateDirectories(platformDirectory).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    ct.ThrowIfCancellationRequested();
                    var directoryName = Path.GetFileName(moduleDirectory);
                    if (directoryName.StartsWith('.'))
                    {
                        continue;
                    }

                    ModulePackage module;
                    try
                    {
                        module = PackageVerifier.LoadInstalledModule(ModulesRoot, moduleDirectory, Trust, Options.AllowUnsignedDev);
                    }
                    catch (Exception exception) when (exception is PackageVerificationException or IOException or UnauthorizedAccessException)
                    {
                        var code = exception is PackageVerificationException verification ? verification.Code : "PACKAGE_ERROR";
                        results.Add(new ModuleProbeResult(directoryName, null, null, [new(code, "error", exception.Message)], false, "rejected-package", exception.Message));
                        continue;
                    }

                    if (section is not null && !string.Equals(module.Manifest.Section, section, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (since is not null && module.Manifest.ReleaseDate < since.Value)
                    {
                        continue;
                    }

                    var binding = FrameworkModuleBinder.Check(framework.Manifest, module.Manifest);
                    if (binding.Count > 0)
                    {
                        var first = binding[0];
                        var status = first.Code switch
                        {
                            ProblemCodes.OutOfFrameworkScope => "out-of-scope",
                            ProblemCodes.IncompatibleFramework or ProblemCodes.IncompatibleFrameworkApi => "incompatible-framework",
                            ProblemCodes.IncompatiblePlatform => "incompatible-platform",
                            _ => "incompatible",
                        };
                        results.Add(new ModuleProbeResult(module.Manifest.Id, module, null, binding, false, status, string.Join("; ", binding.Select(issue => issue.Message))));
                        continue;
                    }

                    if (!admit)
                    {
                        results.Add(new ModuleProbeResult(module.Manifest.Id, module, null, [], false, "candidate", "Passed layout and manifest binding; framework admission not requested."));
                        continue;
                    }

                    worker ??= StartWorker(framework);
                    results.Add(await AdmitWithWorkerAsync(worker, framework, module, ct).ConfigureAwait(false));
                }
            }
        }
        finally
        {
            if (worker is not null)
            {
                await worker.DisposeAsync().ConfigureAwait(false);
            }
        }

        return results;
    }

    public async Task<IReadOnlyList<DiscoveredTarget>> DiscoverAsync(
        FrameworkPackage framework,
        ModulePackage module,
        IReadOnlyList<string> roots,
        bool includeAuxiliaryTargets = false,
        IReadOnlyDictionary<string, string>? options = null,
        Action<ProgressEvent>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(framework);
        ArgumentNullException.ThrowIfNull(module);
        var worker = StartWorker(framework);
        try
        {
            var admitted = await EnsureAdmittedAsync(worker, framework, module, ct).ConfigureAwait(false);
            var request = new DiscoveryRequest(admitted, roots, includeAuxiliaryTargets, options ?? new Dictionary<string, string>());
            var targets = await worker.DiscoverAsync(request, ct).ConfigureAwait(false);
            var enabledApps = Preferences.GetEnabledApps(framework.Manifest.Id, admitted.Manifest.TargetPlatform, admitted.Manifest.Id);
            if (enabledApps is null)
            {
                return targets;
            }

            return targets.Where(target => string.IsNullOrEmpty(target.AppId) || enabledApps.Contains(target.AppId)).ToArray();
        }
        finally
        {
            await worker.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async Task<ExecutionPlan> PlanAsync(
        FrameworkPackage framework,
        ModulePackage module,
        IReadOnlyList<TargetRef> targets,
        IReadOnlyDictionary<string, string>? options = null,
        CancellationToken ct = default)
    {
        var outcome = await ExecuteAsync(framework, module, targets, options, apply: false, dryRun: true, progress: null, ct).ConfigureAwait(false);
        return outcome.Plan;
    }

    public Task<HostRunOutcome> RunAsync(
        FrameworkPackage framework,
        ModulePackage module,
        IReadOnlyList<TargetRef> targets,
        IReadOnlyDictionary<string, string>? options = null,
        Action<ProgressEvent>? progress = null,
        CancellationToken ct = default) =>
        ExecuteAsync(framework, module, targets, options, apply: true, dryRun: false, progress, ct);

    private async Task<HostRunOutcome> ExecuteAsync(
        FrameworkPackage framework,
        ModulePackage module,
        IReadOnlyList<TargetRef> targets,
        IReadOnlyDictionary<string, string>? options,
        bool apply,
        bool dryRun,
        Action<ProgressEvent>? progress,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(framework);
        ArgumentNullException.ThrowIfNull(module);
        if (targets is null)
        {
            throw new ArgumentNullException(nameof(targets));
        }

        var worker = StartWorker(framework);
        try
        {
            var admitted = await EnsureAdmittedAsync(worker, framework, module, ct).ConfigureAwait(false);
            var requestOptions = options is null ? new Dictionary<string, string>() : new Dictionary<string, string>(options);
            var plan = await worker.PlanAsync(new ExecutionRequest(admitted, targets, requestOptions, DryRun: dryRun), ct).ConfigureAwait(false);
            if (!apply || dryRun)
            {
                return new HostRunOutcome(framework, admitted, plan, null, null, null);
            }

            var started = DateTimeOffset.UtcNow;
            var runId = Guid.NewGuid().ToString("N");
            var runDirectory = Path.Combine(RunsRoot, runId);
            Directory.CreateDirectory(runDirectory);
            var context = new ApplyContext(
                runId,
                runDirectory,
                Environment.IsPrivilegedProcess,
                framework.Manifest.Permissions.ToArray(),
                admitted.Manifest.TargetPlatform);
            var result = await worker.ApplyAsync(plan, context, progress, ct).ConfigureAwait(false);
            var receipt = new RunReceipt(
                runId,
                started,
                DateTimeOffset.UtcNow,
                HostVersion,
                framework.Manifest.Id,
                framework.Manifest.Version,
                admitted.Manifest.Id,
                admitted.ContentSha256,
                result.Status,
                result.Targets,
                result.FileCommits ?? [],
                result.RollbackToken);
            var receiptPath = Path.Combine(ReceiptsRoot, runId + ".json");
            FileSafety.WriteAtomic(receiptPath, JsonSerializer.SerializeToUtf8Bytes(receipt, PatchbayJson.IndentedOptions));
            return new HostRunOutcome(framework, admitted, plan, result, receipt, runId);
        }
        finally
        {
            await worker.DisposeAsync().ConfigureAwait(false);
        }
    }

    private FrameworkWorkerClient StartWorker(FrameworkPackage framework) =>
        FrameworkWorkerClient.Start(framework.RootPath, Options.WorkerAssemblyPath);

    private async Task<ModulePackage> EnsureAdmittedAsync(FrameworkWorkerClient worker, FrameworkPackage framework, ModulePackage module, CancellationToken ct)
    {
        var validation = await worker.ValidateAsync(module, ct).ConfigureAwait(false);
        if (!validation.IsValid || validation.Admission is null)
        {
            var detail = validation.Issues.Count == 0 ? "Framework rejected the module without details." : string.Join("; ", validation.Issues.Select(issue => issue.Code + ": " + issue.Message));
            throw new FrameworkRejectedException("MODULE_REJECTED", detail);
        }

        var payloadSha = PackageVerifier.ComputePayloadSha256(module);
        var admissionIssues = AdmissionStore.Check(validation.Admission, framework, module, payloadSha);
        if (admissionIssues.Count > 0)
        {
            throw new FrameworkRejectedException(admissionIssues[0].Code, string.Join("; ", admissionIssues.Select(issue => issue.Message)));
        }

        var admissionPath = AdmissionStore.AdmissionPath(DataDirectory, framework.Manifest.Id, module.Manifest.TargetPlatform, module.Manifest.Id);
        AdmissionStore.Save(admissionPath, validation.Admission);
        return module with { Admission = validation.Admission };
    }

    private async Task<ModuleProbeResult> AdmitWithWorkerAsync(FrameworkWorkerClient worker, FrameworkPackage framework, ModulePackage module, CancellationToken ct)
    {
        try
        {
            var validation = await worker.ValidateAsync(module, ct).ConfigureAwait(false);
            if (!validation.IsValid || validation.Admission is null)
            {
                var detail = validation.Issues.Count == 0 ? "Framework rejected the module." : string.Join("; ", validation.Issues.Select(issue => issue.Code + ": " + issue.Message));
                return new ModuleProbeResult(module.Manifest.Id, module, validation.Admission, validation.Issues, false, "rejected-by-framework", detail);
            }

            var payloadSha = PackageVerifier.ComputePayloadSha256(module);
            var issues = AdmissionStore.Check(validation.Admission, framework, module, payloadSha);
            if (issues.Count > 0)
            {
                return new ModuleProbeResult(module.Manifest.Id, module, validation.Admission, issues, false, "admission-mismatch", string.Join("; ", issues.Select(issue => issue.Message)));
            }

            var admissionPath = AdmissionStore.AdmissionPath(DataDirectory, framework.Manifest.Id, module.Manifest.TargetPlatform, module.Manifest.Id);
            AdmissionStore.Save(admissionPath, validation.Admission);
            return new ModuleProbeResult(module.Manifest.Id, module with { Admission = validation.Admission }, validation.Admission, [], true, "admitted", "Framework validated the payload and issued an admission stamp.");
        }
        catch (Exception exception) when (exception is FrameworkRejectedException or InvalidDataException or IOException)
        {
            var code = exception is FrameworkRejectedException rejected ? rejected.Code : "ADMISSION_ERROR";
            return new ModuleProbeResult(module.Manifest.Id, module, null, [new(code, "error", exception.Message)], false, "rejected-by-framework", exception.Message);
        }
    }

    public IReadOnlyList<RunReceipt> GetReceipts()
    {
        var receipts = new List<RunReceipt>();
        if (!Directory.Exists(ReceiptsRoot))
        {
            return receipts;
        }

        foreach (var file in Directory.EnumerateFiles(ReceiptsRoot, "*.json").OrderByDescending(File.GetLastWriteTimeUtc))
        {
            try
            {
                var receipt = JsonSerializer.Deserialize<RunReceipt>(File.ReadAllBytes(file), PatchbayJson.Options);
                if (receipt is not null)
                {
                    receipts.Add(receipt);
                }
            }
            catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
            {
            }
        }

        return receipts;
    }

    public RunReceipt? GetReceipt(string runId)
    {
        var path = ReceiptPath(runId);
        if (!File.Exists(path))
        {
            return null;
        }

        return JsonSerializer.Deserialize<RunReceipt>(File.ReadAllBytes(path), PatchbayJson.Options);
    }

    public RollbackOutcome Rollback(string runId)
    {
        var receipt = GetReceipt(runId) ?? throw new FileNotFoundException("Receipt not found: " + runId);
        var commits = receipt.FileCommits ?? [];
        if (commits.Count == 0)
        {
            return new RollbackOutcome(0, "This receipt has no host-managed file commits to roll back.");
        }

        var restored = 0;
        foreach (var commit in commits.Reverse())
        {
            FileTransactions.Rollback(commit);
            restored++;
        }

        return new RollbackOutcome(restored, $"Restored {restored} file(s) from verified original backups.");
    }

    private string ReceiptPath(string runId)
    {
        if (string.IsNullOrWhiteSpace(runId) || runId.Length > 128 || runId.IndexOfAny(['/', '\\', ':', '.']) >= 0 || !runId.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException("Invalid run id.", nameof(runId));
        }

        return Path.Combine(ReceiptsRoot, runId + ".json");
    }

    private static void CopyPackageDirectory(string source, string destination, string allowedRoot)
    {
        var fullSource = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullAllowed = Path.GetFullPath(allowedRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullDestination = Path.GetFullPath(destination);
        if (!fullDestination.StartsWith(fullAllowed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Install destination escapes the package root.");
        }

        FileSafety.RejectLinks(fullSource);
        var parent = Path.GetDirectoryName(fullDestination)!;
        Directory.CreateDirectory(parent);
        var staging = fullDestination + ".installing-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(staging);
            foreach (var file in Directory.EnumerateFiles(fullSource, "*", SearchOption.AllDirectories))
            {
                FileSafety.RejectLinks(file);
                var relative = Path.GetRelativePath(fullSource, file);
                var target = Path.Combine(staging, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: false);
            }

            Directory.Move(staging, fullDestination);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
    }

}
