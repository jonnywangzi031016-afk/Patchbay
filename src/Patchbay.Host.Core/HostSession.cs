using Patchbay.Host.Abstractions;

namespace Patchbay.Host.Core;

/// <summary>
/// Concrete host session used inside a framework worker. File operations go through the same
/// managed transaction implementation the host uses, including backups, journaling and recovery.
/// </summary>
public class HostSession : IHostSession, IFileTransactions
{
    private readonly Action<ProgressEvent>? progress;

    public HostSession(
        string runId,
        string stateDirectory,
        bool isElevated,
        IReadOnlySet<string> grantedPermissions,
        Action<ProgressEvent>? progress = null)
    {
        RunId = runId;
        StateDirectory = stateDirectory;
        IsElevated = isElevated;
        GrantedPermissions = grantedPermissions;
        this.progress = progress;
    }

    public string RunId { get; }

    public string StateDirectory { get; }

    public bool IsElevated { get; }

    public IReadOnlySet<string> GrantedPermissions { get; }

    public IFileTransactions Files =>
        GrantedPermissions.Contains("target.modify")
            ? this
            : throw new HostCapabilityDeniedException("The framework did not declare or receive the target.modify permission.");

    public void Report(ProgressEvent progressEvent)
    {
        try
        {
            progress?.Invoke(progressEvent);
        }
        catch (Exception)
        {
            // Progress sinks must never interrupt or invalidate a file transaction.
        }
    }

    async Task<IFileStage> IFileTransactions.StageAsync(string targetPath, CancellationToken ct)
    {
        if (!GrantedPermissions.Contains("target.modify"))
        {
            throw new HostCapabilityDeniedException("The framework did not declare or receive the target.modify permission.");
        }

        return await FileTransactions.StageAsync(targetPath, ct).ConfigureAwait(false);
    }
}
