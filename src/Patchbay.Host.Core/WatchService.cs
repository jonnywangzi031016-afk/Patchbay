using Patchbay.Host.Abstractions;

namespace Patchbay.Host.Core;

public sealed record WatchCycleResult(
    DateTimeOffset CompletedUtc,
    int Cycle,
    FrameworkPackage Framework,
    ModulePackage Module,
    IReadOnlyList<DiscoveredTarget> Targets,
    IReadOnlyList<DiscoveredTarget> StableTargets,
    ExecutionPlan? Plan,
    ExecutionResult? Result,
    string? RunId);

/// <summary>
/// Safe polling monitor for one framework/module pair. A target must be observed eligible with the same
/// fingerprint on two consecutive scans before --apply submits it. Any failed apply resets the stability state.
/// </summary>
public sealed class WatchService
{
    private readonly PatchbayHost host;
    private readonly string frameworkId;
    private readonly string moduleId;
    private readonly IReadOnlyList<string> roots;
    private readonly string? targetPlatform;
    private readonly bool includeAuxiliary;
    private readonly IReadOnlyDictionary<string, string> options;
    private readonly bool apply;
    private readonly Action<ProgressEvent>? progress;
    private Dictionary<string, string> previous = new(StringComparer.OrdinalIgnoreCase);
    private int cycle;

    public WatchService(
        PatchbayHost host,
        string frameworkId,
        string moduleId,
        IReadOnlyList<string> roots,
        string? targetPlatform = null,
        bool includeAuxiliary = false,
        IReadOnlyDictionary<string, string>? options = null,
        bool apply = false,
        Action<ProgressEvent>? progress = null)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        this.frameworkId = frameworkId ?? throw new ArgumentNullException(nameof(frameworkId));
        this.moduleId = moduleId ?? throw new ArgumentNullException(nameof(moduleId));
        this.roots = roots ?? throw new ArgumentNullException(nameof(roots));
        this.targetPlatform = targetPlatform;
        this.includeAuxiliary = includeAuxiliary;
        this.options = options is null ? new Dictionary<string, string>() : new Dictionary<string, string>(options, StringComparer.Ordinal);
        this.apply = apply;
        this.progress = progress;
    }

    public int CompletedCycles => cycle;

    public void Reset()
    {
        previous.Clear();
    }

    public async Task<WatchCycleResult> RunCycleAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var framework = host.GetFramework(frameworkId) ?? throw new InvalidOperationException($"Framework '{frameworkId}' is not installed for {PatchbayHost.CurrentRuntimePlatform}.");
        var probes = await host.ProbeModulesAsync(framework, targetPlatform, admit: true, ct: ct).ConfigureAwait(false);
        var matches = probes.Where(probe => probe.Admitted && probe.Package is not null && string.Equals(probe.Package.Manifest.Id, moduleId, StringComparison.Ordinal)).ToList();
        if (matches.Count == 0)
        {
            var related = probes.Where(probe => string.Equals(probe.ModuleId, moduleId, StringComparison.Ordinal)).Select(probe => probe.Status + ": " + probe.Detail).ToList();
            throw new InvalidOperationException($"Module '{moduleId}' is not admitted for framework '{framework.Manifest.Id}'." + (related.Count > 0 ? " " + string.Join(" | ", related) : string.Empty));
        }

        if (matches.Count > 1)
        {
            throw new InvalidOperationException($"Module '{moduleId}' is admitted for multiple target platforms; specify --target-platform.");
        }

        var module = matches[0].Package!;
        var targets = await host.DiscoverAsync(framework, module, roots, includeAuxiliary, options, progress, ct).ConfigureAwait(false);
        var candidates = targets.Where(target => target.Eligible).ToList();
        var stable = new List<DiscoveredTarget>();
        var next = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var fingerprint = FingerprintOf(target);
            if (fingerprint.Length == 0)
            {
                continue;
            }

            var key = target.Target.Kind + "|" + Path.GetFullPath(target.Target.Locator);
            if (previous.TryGetValue(key, out var old) && string.Equals(old, fingerprint, StringComparison.OrdinalIgnoreCase))
            {
                stable.Add(target);
            }

            next[key] = fingerprint;
        }

        previous = next;
        cycle++;
        ExecutionPlan? plan = null;
        ExecutionResult? result = null;
        string? runId = null;
        if (apply && stable.Count > 0)
        {
            var targetRefs = stable.Select(target => new TargetRef(target.Target.Kind, target.Target.Locator)).ToArray();
            var applied = await host.RunAsync(framework, module, targetRefs, options, progress, ct).ConfigureAwait(false);
            plan = applied.Plan;
            result = applied.Result;
            runId = applied.RunId;
            if (result?.Status is not (ExecutionStatus.Completed or ExecutionStatus.AlreadyApplied or ExecutionStatus.NothingToDo))
            {
                previous.Clear();
            }
        }

        return new WatchCycleResult(DateTimeOffset.UtcNow, cycle, framework, module, targets, stable, plan, result, runId);
    }

    private static string FingerprintOf(DiscoveredTarget target)
    {
        if (!string.IsNullOrEmpty(target.Fingerprint))
        {
            return target.Fingerprint!;
        }

        if (target.Target.Kind.StartsWith("file.", StringComparison.Ordinal) && File.Exists(target.Target.Locator))
        {
            try
            {
                return PackageCrypto.Sha256File(target.Target.Locator);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return string.Empty;
            }
        }

        return string.Empty;
    }
}
