namespace Patchbay.Host.Abstractions;

/// <summary>Host-provided capabilities available to a framework during ApplyAsync.</summary>
public interface IHostSession
{
    string RunId { get; }

    /// <summary>Per-run writable scratch directory; the host cleans it up.</summary>
    string StateDirectory { get; }

    bool IsElevated { get; }

    IReadOnlySet<string> GrantedPermissions { get; }

    /// <summary>Report progress. Thread-safe, must not throw, and cannot abort the transaction.</summary>
    void Report(ProgressEvent progress);

    /// <summary>Available only when target.modify is granted; handles backups, atomic replace and journaling.</summary>
    IFileTransactions Files { get; }
}

public sealed record ProgressEvent(
    string Phase,
    string Message,
    int Index = 0,
    int Total = 0,
    double? Fraction = null);

public interface IFileTransactions
{
    /// <summary>Open a staged copy for a managed file transaction on targetPath.</summary>
    Task<IFileStage> StageAsync(string targetPath, CancellationToken ct);
}

public interface IFileStage : IAsyncDisposable
{
    string TargetPath { get; }

    string OriginalSha256 { get; }

    string BackupPath { get; }

    /// <summary>Read/write, seekable staged copy. The framework only modifies this stream.</summary>
    FileStream OpenStaged();

    /// <summary>Verify the target is unchanged, swap atomically, verify the output and journal the commit.</summary>
    Task<CommitReceipt> CommitAsync(CancellationToken ct);
}

public sealed record CommitReceipt(
    string TargetPath,
    string BeforeSha256,
    string AfterSha256,
    string BackupPath,
    string TransactionId);

/// <summary>Run receipt persisted by the host for audit and rollback. ModuleId already carries its date version.</summary>
public sealed record RunReceipt(
    string RunId,
    DateTimeOffset StartedUtc,
    DateTimeOffset FinishedUtc,
    string HostVersion,
    string FrameworkId,
    string FrameworkVersion,
    string ModuleId,
    string ModuleContentSha256,
    ExecutionStatus Status,
    IReadOnlyList<TargetOutcome> Targets,
    IReadOnlyList<CommitReceipt> FileCommits,
    string? RollbackToken);
