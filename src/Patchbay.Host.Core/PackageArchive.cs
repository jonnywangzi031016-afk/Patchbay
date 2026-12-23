using System.IO.Compression;

namespace Patchbay.Host.Core;

/// <summary>Extracts standardized single-file Patchbay packages (.pbfw / .pbmd, ZIP containers) into a private temporary directory.</summary>
public sealed class ExtractedPackage : IDisposable
{
    private readonly string tempRoot;

    internal ExtractedPackage(string tempRoot, string rootPath)
    {
        this.tempRoot = tempRoot;
        RootPath = rootPath;
    }

    public string RootPath { get; }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}

public static class PackageArchive
{
    public const string FrameworkExtension = ".pbfw";
    public const string ModuleExtension = ".pbmd";
    public const string LegacyArchiveExtension = ".zip";

    public static ExtractedPackage Extract(string archivePath, string expectedManifestFile, string? expectedExtension = null)
    {
        if (!File.Exists(archivePath))
        {
            throw new FileNotFoundException("Package archive was not found.", archivePath);
        }

        if (expectedExtension is not null &&
            !Path.GetExtension(archivePath).Equals(expectedExtension, StringComparison.OrdinalIgnoreCase) &&
            !Path.GetExtension(archivePath).Equals(LegacyArchiveExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Expected a {expectedExtension} package (or .zip archive): {Path.GetFileName(archivePath)}");
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), "PatchbayPackage-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempRoot);
            using (var archive = ZipFile.OpenRead(archivePath))
            {
                foreach (var entry in archive.Entries)
                {
                    var relative = entry.FullName.Replace('\\', '/');
                    if (relative.EndsWith('/'))
                    {
                        continue;
                    }

                    if (relative.StartsWith('/') || relative.Contains(':') || relative.Split('/').Any(part => part is ".." or "." or ""))
                    {
                        throw new InvalidDataException("Package archive contains an unsafe path: " + entry.FullName);
                    }

                    var destination = Path.GetFullPath(Path.Combine(tempRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
                    if (!destination.StartsWith(tempRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("Package archive entry escapes the extraction directory: " + entry.FullName);
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    entry.ExtractToFile(destination, overwrite: true);
                }
            }

            var root = tempRoot;
            if (!File.Exists(Path.Combine(root, expectedManifestFile)))
            {
                var manifests = Directory.EnumerateFiles(tempRoot, expectedManifestFile, SearchOption.AllDirectories).ToList();
                if (manifests.Count != 1)
                {
                    throw new InvalidDataException($"Package archive must contain exactly one {expectedManifestFile} manifest.");
                }

                root = Path.GetDirectoryName(manifests[0])!;
            }

            return new ExtractedPackage(tempRoot, root);
        }
        catch
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }

            throw;
        }
    }
}
