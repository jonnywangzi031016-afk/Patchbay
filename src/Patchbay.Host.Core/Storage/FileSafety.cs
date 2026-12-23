using System.Security.Cryptography;
using System.Text;

namespace Patchbay.Host.Core;

/// <summary>Filesystem safety primitives shared by host transactions and package operations.</summary>
public static class FileSafety
{
    public static void RejectLinks(string path)
    {
        var full = Path.GetFullPath(path);
        for (string? current = full; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Reparse point requires an ordinary path: " + current);
            }
        }
    }

    public static void WriteAtomic(string path, byte[] bytes, bool overwrite = true)
    {
        path = Path.GetFullPath(path);
        RejectLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }

            if (overwrite && File.Exists(path))
            {
                File.Replace(temp, path, null);
            }
            else
            {
                File.Move(temp, path);
            }
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    public static string SiblingTemp(string path) => Path.Combine(Path.GetDirectoryName(path)!, ".pb-" + Guid.NewGuid().ToString("N") + ".tmp");

    public static void CopyDurable(Stream source, string destination, CancellationToken cancellation)
    {
        source.Position = 0;
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1024 * 1024, FileOptions.WriteThrough);
        var buffer = new byte[1024 * 1024];
        int count;
        while ((count = source.Read(buffer)) > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            output.Write(buffer, 0, count);
        }

        output.Flush(true);
    }

    public static IDisposable Lock(string identity) => new MutationLock(identity);

    private sealed class MutationLock : IDisposable
    {
        private readonly Mutex mutex;

        public MutationLock(string identity)
        {
            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(identity).ToUpperInvariant())));
            mutex = new Mutex(false, "Patchbay.Host." + id);
            bool acquired;
            try
            {
                acquired = mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            if (!acquired)
            {
                mutex.Dispose();
                throw new IOException("Another Patchbay operation is already using this file.");
            }
        }

        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }
}
