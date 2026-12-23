using System.Text.Json;
using Patchbay.Host.Abstractions;

namespace Patchbay.Host.Core;

/// <summary>Journal persisted beside original backups while a managed file replacement is in flight.</summary>
public sealed record HostTransactionJournal(
    string Target,
    string BeforeSha256,
    string AfterSha256,
    string BackupPath,
    string State,
    DateTimeOffset UpdatedUtc);

/// <summary>Host-owned managed file transactions: durable backup, staged copy, atomic replace, journal, rollback and recovery.</summary>
public static class FileTransactions
{
    private const string Prepared = "Prepared";
    private const string Committed = "Committed";
    private const string Aborted = "Aborted";

    public static string BackupDirectory(string target) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target))!, ".host-backups");

    public static string BackupPath(string target, string originalHash) =>
        Path.Combine(BackupDirectory(target), originalHash.ToUpperInvariant() + ".bak");

    public static string JournalPath(string target) =>
        Path.Combine(BackupDirectory(target), Path.GetFileName(target) + ".transaction.json");

    public static async Task<IFileStage> StageAsync(string targetPath, CancellationToken ct = default)
    {
        var target = Path.GetFullPath(targetPath);
        FileSafety.RejectLinks(target);
        if (!File.Exists(target))
        {
            throw new FileNotFoundException("Target file does not exist.", target);
        }

        var gate = FileSafety.Lock(target);
        string? stagePath = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            var backupDirectory = BackupDirectory(target);
            FileSafety.RejectLinks(backupDirectory);
            var journalPath = JournalPath(target);
            if (File.Exists(journalPath))
            {
                var previous = ReadJournal(journalPath);
                if (previous.State == Prepared)
                {
                    throw new IOException("An interrupted transaction requires recovery before another write: " + journalPath);
                }
            }

            var targetInfo = new FileInfo(target);
            var originalTime = targetInfo.LastWriteTimeUtc;
            string originalHash;
            long originalLength;
            using (var input = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan))
            {
                originalLength = input.Length;
                originalHash = PackageCrypto.Sha256Hex(input);
                ct.ThrowIfCancellationRequested();
                var backup = BackupPath(target, originalHash);
                FileSafety.RejectLinks(backup);
                EnsureBackup(input, backup, originalHash, ct);
                stagePath = FileSafety.SiblingTemp(target);
                FileSafety.CopyDurable(input, stagePath, ct);
            }

            var stage = new FileStage(target, stagePath, originalHash, originalLength, originalTime, BackupPath(target, originalHash), gate);
            stagePath = null;
            gate = null!;
            return await Task.FromResult<IFileStage>(stage).ConfigureAwait(false);
        }
        finally
        {
            if (stagePath is not null && File.Exists(stagePath))
            {
                File.Delete(stagePath);
            }

            gate?.Dispose();
        }
    }

    public static string Recover(string targetPath)
    {
        var target = Path.GetFullPath(targetPath);
        FileSafety.RejectLinks(target);
        using var gate = FileSafety.Lock(target);
        var journalPath = JournalPath(target);
        FileSafety.RejectLinks(journalPath);
        if (!File.Exists(journalPath))
        {
            return "No journal";
        }

        var journal = ReadJournal(journalPath);
        if (!string.Equals(Path.GetFullPath(journal.Target), target, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Journal target differs.");
        }

        if (journal.State != Prepared)
        {
            return journal.State;
        }

        var hash = PackageCrypto.Sha256File(target);
        var state = string.Equals(hash, journal.AfterSha256, StringComparison.OrdinalIgnoreCase) ? Committed :
            string.Equals(hash, journal.BeforeSha256, StringComparison.OrdinalIgnoreCase) ? Aborted : "Needs inspection";
        if (state == "Needs inspection")
        {
            throw new IOException("Target is neither recorded input nor output. Preserve the target, journal and backups for inspection.");
        }

        WriteJournal(journalPath, journal with { State = state, UpdatedUtc = DateTimeOffset.UtcNow });
        return state;
    }

    public static HostTransactionJournal ReadJournal(string journalPath)
    {
        FileSafety.RejectLinks(journalPath);
        using var input = new FileStream(journalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > 1024 * 1024)
        {
            throw new InvalidDataException("Transaction journal is too large.");
        }

        HostTransactionJournal journal;
        try
        {
            journal = JsonSerializer.Deserialize<HostTransactionJournal>(input, PatchbayJson.Options)
                ?? throw new InvalidDataException("Empty transaction journal.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Transaction journal is damaged; preserve it and backups before recovery.", exception);
        }

        if (string.IsNullOrWhiteSpace(journal.Target) || !Path.IsPathFullyQualified(journal.Target) ||
            !PackagePathRules.IsValidSha256(journal.BeforeSha256) || !PackagePathRules.IsValidSha256(journal.AfterSha256) ||
            journal.State is not (Prepared or Committed or Aborted))
        {
            throw new InvalidDataException("Transaction journal identity or state is invalid.");
        }

        return journal;
    }

    public static void Rollback(CommitReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var target = Path.GetFullPath(receipt.TargetPath);
        FileSafety.RejectLinks(target);
        if (!PackagePathRules.IsValidSha256(receipt.BeforeSha256) || !PackagePathRules.IsValidSha256(receipt.AfterSha256))
        {
            throw new InvalidDataException("Rollback receipt hashes are invalid.");
        }

        var expectedBackup = BackupPath(target, receipt.BeforeSha256);
        if (!string.Equals(Path.GetFullPath(receipt.BackupPath), expectedBackup, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Rollback receipt backup path does not belong to this target and original hash.");
        }

        using var gate = FileSafety.Lock(target);
        FileSafety.RejectLinks(receipt.BackupPath);
        if (!File.Exists(target))
        {
            throw new FileNotFoundException("Target file is missing; rollback refused.", target);
        }

        if (!File.Exists(receipt.BackupPath))
        {
            throw new FileNotFoundException("Verified original backup is missing.", receipt.BackupPath);
        }

        var currentHash = PackageCrypto.Sha256File(target);
        if (!string.Equals(currentHash, receipt.AfterSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("Target changed since the recorded commit; rollback refused and nothing was modified.");
        }

        var backupHash = PackageCrypto.Sha256File(receipt.BackupPath);
        if (!string.Equals(backupHash, receipt.BeforeSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Preserved backup is corrupt; rollback refused.");
        }

        var stage = FileSafety.SiblingTemp(target);
        var displaced = Path.Combine(BackupDirectory(target), Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".rollback-displaced");
        try
        {
            using (var backup = new FileStream(receipt.BackupPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                FileSafety.CopyDurable(backup, stage, CancellationToken.None);
            }

            if (!string.Equals(PackageCrypto.Sha256File(stage), receipt.BeforeSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Staged rollback copy failed verification.");
            }

            FileSafety.RejectLinks(target);
            using (var current = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (!string.Equals(PackageCrypto.Sha256Hex(current), currentHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("Target changed before rollback commit.");
                }

                File.Replace(stage, target, displaced);
            }

            if (!string.Equals(PackageCrypto.Sha256File(displaced), currentHash, StringComparison.OrdinalIgnoreCase))
            {
                File.Replace(displaced, target, stage + ".unexpected-output");
                throw new IOException("Concurrent replacement detected during rollback; displaced output retained for inspection.");
            }

            if (!string.Equals(PackageCrypto.Sha256File(target), receipt.BeforeSha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Replace(displaced, target, null);
                throw new IOException("Rollback verification failed; original output restored.");
            }

            if (File.Exists(displaced))
            {
                File.Delete(displaced);
            }

            var journalPath = JournalPath(target);
            if (File.Exists(journalPath))
            {
                try
                {
                    var journal = ReadJournal(journalPath);
                    if (string.Equals(journal.AfterSha256, receipt.AfterSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        WriteJournal(journalPath, journal with { State = Aborted, UpdatedUtc = DateTimeOffset.UtcNow });
                    }
                }
                catch (InvalidDataException)
                {
                    // A damaged historical journal does not invalidate a verified rollback.
                }
            }
        }
        finally
        {
            if (File.Exists(stage))
            {
                File.Delete(stage);
            }
        }
    }

    private static void EnsureBackup(Stream original, string backup, string originalHash, CancellationToken ct)
    {
        FileSafety.RejectLinks(backup);
        if (File.Exists(backup))
        {
            if (!string.Equals(PackageCrypto.Sha256File(backup), originalHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Preserved backup is corrupt; it was not overwritten.");
            }

            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        var temp = FileSafety.SiblingTemp(backup);
        try
        {
            FileSafety.CopyDurable(original, temp, ct);
            if (!string.Equals(PackageCrypto.Sha256File(temp), originalHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Backup verification failed.");
            }

            File.Move(temp, backup);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static void WriteJournal(string journalPath, HostTransactionJournal journal)
    {
        FileSafety.WriteAtomic(journalPath, JsonSerializer.SerializeToUtf8Bytes(journal, PatchbayJson.IndentedOptions));
    }

    private sealed class FileStage : IFileStage
    {
        private readonly string originalTime;
        private readonly IDisposable? gate;
        private string? stagePath;
        private bool committed;
        private bool disposed;

        public FileStage(string targetPath, string stagePath, string originalHash, long originalLength, DateTime originalTimeUtc, string backupPath, IDisposable gate)
        {
            TargetPath = targetPath;
            this.stagePath = stagePath;
            OriginalSha256 = originalHash;
            OriginalLength = originalLength;
            originalTime = originalTimeUtc.ToFileTimeUtc().ToString(System.Globalization.CultureInfo.InvariantCulture);
            BackupPath = backupPath;
            this.gate = gate;
        }

        public string TargetPath { get; }

        public string OriginalSha256 { get; }

        public long OriginalLength { get; }

        public string BackupPath { get; }

        public FileStream OpenStaged()
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (committed || stagePath is null)
            {
                throw new InvalidOperationException("The staged copy is already committed.");
            }

            return new FileStream(stagePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 1024 * 1024, FileOptions.WriteThrough);
        }

        public async Task<CommitReceipt> CommitAsync(CancellationToken ct)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (committed || stagePath is null)
            {
                throw new InvalidOperationException("The staged copy is already committed.");
            }

            ct.ThrowIfCancellationRequested();
            var stage = stagePath;
            using (var flush = new FileStream(stage, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 65536, FileOptions.WriteThrough))
            {
                flush.Flush(true);
            }

            var afterHash = PackageCrypto.Sha256File(stage);
            if (!File.Exists(TargetPath) || !string.Equals(PackageCrypto.Sha256File(TargetPath), OriginalSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("Target changed while preparing the transaction; staged output was discarded.");
            }

            if (!File.Exists(BackupPath) || !string.Equals(PackageCrypto.Sha256File(BackupPath), OriginalSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("Original backup changed before commit.");
            }

            File.SetLastWriteTimeUtc(stage, DateTime.FromFileTimeUtc(long.Parse(originalTime, System.Globalization.CultureInfo.InvariantCulture)));
            var journalPath = JournalPath(TargetPath);
            var backupDirectory = Path.GetDirectoryName(BackupPath)!;
            var displaced = Path.Combine(backupDirectory, Path.GetFileName(TargetPath) + "." + Guid.NewGuid().ToString("N") + ".displaced");
            var journal = new HostTransactionJournal(TargetPath, OriginalSha256, afterHash, BackupPath, Prepared, DateTimeOffset.UtcNow);
            WriteJournal(journalPath, journal);

            try
            {
                using (var current = new FileStream(TargetPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (!string.Equals(PackageCrypto.Sha256Hex(current), OriginalSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new IOException("Target changed before commit.");
                    }

                    File.Replace(stage, TargetPath, displaced);
                }

                if (!string.Equals(PackageCrypto.Sha256File(displaced), OriginalSha256, StringComparison.OrdinalIgnoreCase))
                {
                    var quarantine = displaced + ".unexpected-output";
                    File.Replace(displaced, TargetPath, quarantine);
                    throw new IOException("Concurrent replacement detected; displaced input restored and output retained at " + quarantine);
                }

                if (!string.Equals(PackageCrypto.Sha256File(TargetPath), afterHash, StringComparison.OrdinalIgnoreCase))
                {
                    File.Replace(displaced, TargetPath, null);
                    throw new IOException("Post-commit verification failed; previous input restored.");
                }
            }
            catch
            {
                // Prepared remains durable on disk so Recover can classify the actual file state.
                throw;
            }

            stagePath = null;
            WriteJournal(journalPath, journal with { State = Committed, UpdatedUtc = DateTimeOffset.UtcNow });
            if (File.Exists(displaced))
            {
                File.Delete(displaced);
            }

            committed = true;
            return await Task.FromResult(new CommitReceipt(TargetPath, OriginalSha256, afterHash, BackupPath, journalPath)).ConfigureAwait(false);
        }

        public ValueTask DisposeAsync()
        {
            if (disposed)
            {
                return ValueTask.CompletedTask;
            }

            disposed = true;
            try
            {
                if (stagePath is not null && File.Exists(stagePath))
                {
                    File.Delete(stagePath);
                }
            }
            catch (IOException)
            {
                // Best-effort cleanup; a leftover sibling temp is harmless.
            }
            finally
            {
                gate?.Dispose();
            }

            return ValueTask.CompletedTask;
        }
    }
}
