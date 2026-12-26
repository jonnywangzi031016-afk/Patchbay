using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using static Patchbay.Localization.Localizer;

namespace Patchbay.Launcher;

internal static class Program
{
    private const string ResourceName = "Patchbay.Bundle.zip";

    [STAThread]
    private static int Main(string[] args)
    {
        var extractOnly = false;
        var prepareOnly = false;
        string? baseOverride = null;
        string? dataOverride = null;
        string? languageOverride = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--extract-only" && i + 1 < args.Length)
            {
                extractOnly = true;
                baseOverride = args[++i];
            }
            else if (args[i] == "--prepare-only")
            {
                prepareOnly = true;
            }
            else if (args[i] == "--root" && i + 1 < args.Length)
            {
                baseOverride = args[++i];
            }
            else if (args[i] == "--data" && i + 1 < args.Length)
            {
                dataOverride = args[++i];
            }
            else if (args[i] == "--lang" && i + 1 < args.Length)
            {
                languageOverride = args[++i];
            }
        }

        try
        {
            Configure(languageOverride);
            var version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.2.0";
            var baseDirectory = Path.GetFullPath(baseOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Patchbay"));
            var cacheDirectory = Path.Combine(baseDirectory, "bundle", version);
            var dataDirectory = Path.GetFullPath(dataOverride ?? Path.Combine(baseDirectory, "data"));
            var bundle = ReadEmbeddedBundle();
            var hash = Convert.ToHexString(SHA256.HashData(bundle)).ToLowerInvariant();
            using (var extractionLock = new Mutex(false, "Local\\Patchbay.Bundle." + version))
            {
                var lockTaken = false;
                try
                {
                    try
                    {
                        lockTaken = extractionLock.WaitOne(TimeSpan.FromSeconds(120));
                    }
                    catch (AbandonedMutexException)
                    {
                        lockTaken = true;
                    }

                    if (!lockTaken)
                    {
                        throw new TimeoutException("Timed out waiting for another Patchbay instance to finish unpacking.");
                    }

                    EnsureExtracted(cacheDirectory, bundle, hash);
                    SeedDefaultData(cacheDirectory, dataDirectory);
                }
                finally
                {
                    if (lockTaken)
                    {
                        extractionLock.ReleaseMutex();
                    }
                }
            }

            if (extractOnly || prepareOnly)
            {
                return 0;
            }

            var desktop = Path.Combine(cacheDirectory, "desktop", "Patchbay.Desktop.exe");
            if (!File.Exists(desktop))
            {
                throw new FileNotFoundException("The bundled desktop shell is missing after extraction.", desktop);
            }

            var start = new ProcessStartInfo
            {
                FileName = desktop,
                WorkingDirectory = Path.GetDirectoryName(desktop)!,
                UseShellExecute = true,
                Arguments = "--data \"" + dataDirectory.Replace("\"", string.Empty) + "\" --allow-unsigned-dev" +
                    (languageOverride is null ? string.Empty : " --lang \"" + languageOverride.Replace("\"", string.Empty) + "\""),
            };
            Process.Start(start)?.Dispose();
            return 0;
        }
        catch (Exception exception)
        {
            if (!extractOnly && !prepareOnly)
            {
                MessageBox.Show(exception.Message, T("Patchbay could not start", "Patchbay 无法启动"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            return 1;
        }
    }

    private static byte[] ReadEmbeddedBundle()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("This launcher was built without an embedded Patchbay bundle. Run package-exe.ps1.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static void EnsureExtracted(string cacheDirectory, byte[] bundle, string expectedHash)
    {
        var marker = Path.Combine(cacheDirectory, ".bundle.sha256");
        var desktop = Path.Combine(cacheDirectory, "desktop", "Patchbay.Desktop.exe");
        if (File.Exists(marker) && File.Exists(desktop) &&
            string.Equals(File.ReadAllText(marker).Trim(), expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (Directory.Exists(cacheDirectory))
        {
            Directory.Delete(cacheDirectory, recursive: true);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(cacheDirectory)!);
        var temporary = cacheDirectory + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(temporary);
            using (var archive = new ZipArchive(new MemoryStream(bundle, writable: false), ZipArchiveMode.Read))
            {
                foreach (var entry in archive.Entries)
                {
                    var relative = entry.FullName.Replace('\\', '/');
                    if (relative.EndsWith('/'))
                    {
                        continue;
                    }

                    var destination = Path.GetFullPath(Path.Combine(temporary, relative.Replace('/', Path.DirectorySeparatorChar)));
                    if (!destination.StartsWith(temporary + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("Bundle entry escapes the extraction directory: " + entry.FullName);
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    entry.ExtractToFile(destination, overwrite: true);
                }
            }

            File.WriteAllText(Path.Combine(temporary, ".bundle.sha256"), expectedHash, new UTF8Encoding(false));
            Directory.Move(temporary, cacheDirectory);
        }
        finally
        {
            if (Directory.Exists(temporary))
            {
                Directory.Delete(temporary, recursive: true);
            }
        }
    }

    private static void SeedDefaultData(string cacheDirectory, string dataDirectory)
    {
        var seed = Path.Combine(cacheDirectory, "seed-data");
        if (!Directory.Exists(seed))
        {
            return;
        }

        var expectedBundle = File.ReadAllText(Path.Combine(cacheDirectory, ".bundle.sha256")).Trim();
        var marker = Path.Combine(dataDirectory, ".seed-bundle-sha256");
        var isEmpty = !Directory.Exists(dataDirectory) || !Directory.EnumerateFileSystemEntries(dataDirectory).Any();
        if (!isEmpty && File.Exists(marker) && string.Equals(File.ReadAllText(marker).Trim(), expectedBundle, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // First run seeds everything. On a newer bundle, merge updated built-in framework/modules over
        // the same package paths while preserving receipts, trust keys, preferences and extra packages.
        CopyDirectory(seed, dataDirectory, overwrite: !isEmpty);
        File.WriteAllText(marker, expectedBundle, new UTF8Encoding(false));
    }

    private static void CopyDirectory(string source, string destination, bool overwrite)
    {
        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite);
        }
    }
}
