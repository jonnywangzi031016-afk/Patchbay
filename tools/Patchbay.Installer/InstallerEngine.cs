using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Patchbay.Installer;

public static class InstallerEngine
{
    public enum InstallDirectoryState
    {
        New,
        Empty,
        ExistingPatchbay,
        Unrelated,
        Invalid,
    }

    private const string BundleResourceName = "Patchbay.Bundle.zip";
    private const string InstallInfoFile = ".install.json";
    private const string DataMarkerFile = ".patchbay-data";
    private const string UninstallRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Patchbay";
    public static string Version => typeof(InstallerEngine).Assembly.GetName().Version?.ToString(3) ?? "0.2.0";

    public static byte[] ReadEmbeddedBundle()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(BundleResourceName)
            ?? throw new InvalidOperationException("This installer was built without an embedded Patchbay bundle. Run package-installer.ps1.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    public static void Install(InstallerOptions options, Action<string>? progress = null)
    {
        var installDirectory = options.ResolveInstallDirectory();
        var dataDirectory = options.ResolveDataDirectory();
        var startMenuDirectory = options.ResolveStartMenuDirectory();
        var desktopDirectory = options.ResolveDesktopDirectory();
        RejectRootDirectory(installDirectory, "install");
        RejectRootDirectory(dataDirectory, "data");
        EnsureInstallAndDataDoNotOverlap(installDirectory, dataDirectory);

        var installingIntoVerifiedUpgrade = false;
        if (Directory.Exists(installDirectory) && Directory.EnumerateFileSystemEntries(installDirectory).Any())
        {
            if (!IsVerifiedPatchbayInstall(installDirectory, out var reason))
            {
                throw new InvalidOperationException(
                    "The selected install folder is not empty and is not a verified Patchbay installation. Nothing was deleted or changed. Choose a new or empty folder. " + reason);
            }

            installingIntoVerifiedUpgrade = true;
        }

        var bundle = ReadEmbeddedBundle();
        var staging = Path.Combine(Path.GetTempPath(), "PatchbaySetup-" + Guid.NewGuid().ToString("N"));
        try
        {
            progress?.Invoke("Extracting application files...");
            Directory.CreateDirectory(staging);
            ExtractZip(bundle, staging);

            progress?.Invoke(installingIntoVerifiedUpgrade ? "Updating verified Patchbay installation in place..." : "Installing application files...");
            // Never delete the install directory. New/empty directories are populated directly; verified
            // previous Patchbay installs are updated by overwriting only files present in the new bundle.
            if (installingIntoVerifiedUpgrade)
            {
                progress?.Invoke("Closing running Patchbay processes from the install folder...");
                StopProcessesRunningFrom(installDirectory);
            }

            Directory.CreateDirectory(installDirectory);
            try
            {
                CopyDirectory(staging, installDirectory, overwrite: true);
            }
            catch (IOException exception)
            {
                throw new InvalidOperationException(
                    "Could not write the application files. Close any running Patchbay window or process and try again. No files or folders were deleted. " + exception.Message, exception);
            }

            var processPath = Environment.ProcessPath ?? Application.ExecutablePath;
            var uninstallerPath = Path.Combine(installDirectory, "Uninstall.exe");
            if (!string.Equals(Path.GetFullPath(processPath), Path.GetFullPath(uninstallerPath), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(processPath, uninstallerPath, overwrite: true);
            }

            var installInfo = new Dictionary<string, string>
            {
                ["product"] = "Patchbay",
                ["schema"] = "1",
                ["version"] = Version,
                ["dataDirectory"] = dataDirectory,
                ["startMenuDirectory"] = startMenuDirectory,
                ["desktopDirectory"] = desktopDirectory,
                ["executable"] = "Patchbay.exe",
            };
            File.WriteAllText(Path.Combine(installDirectory, InstallInfoFile), JsonSerializer.Serialize(installInfo, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            Directory.CreateDirectory(dataDirectory);
            var dataMarker = Path.Combine(dataDirectory, DataMarkerFile);
            if (!File.Exists(dataMarker))
            {
                File.WriteAllText(dataMarker, "Patchbay user data marker. This directory was created or adopted by the Patchbay installer." + Environment.NewLine, new UTF8Encoding(false));
            }

            if (!options.NoShortcuts)
            {
                progress?.Invoke("Creating shortcuts...");
                var target = GetInstalledExecutablePath(installDirectory);
                if (!File.Exists(target))
                {
                    throw new FileNotFoundException("The installed Patchbay.exe is missing.", target);
                }

                CreateShortcut(Path.Combine(startMenuDirectory, "Patchbay.lnk"), target, Path.GetDirectoryName(target)!);
                if (!string.IsNullOrWhiteSpace(desktopDirectory))
                {
                    CreateShortcut(Path.Combine(desktopDirectory, "Patchbay.lnk"), target, Path.GetDirectoryName(target)!);
                }
            }

            if (!options.NoRegistry)
            {
                progress?.Invoke("Registering uninstaller...");
                RegisterUninstall(installDirectory, dataDirectory, uninstallerPath);
            }

            progress?.Invoke("Installation complete.");
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                try
                {
                    Directory.Delete(staging, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    public static void Uninstall(InstallerOptions options, Action<string>? progress = null)
    {
        var installDirectory = options.ResolveInstallDirectory();
        RejectRootDirectory(installDirectory, "install");
        if (!Directory.Exists(installDirectory))
        {
            progress?.Invoke("Patchbay is not installed in that directory.");
            return;
        }

        if (!IsVerifiedPatchbayInstall(installDirectory, out var reason))
        {
            throw new InvalidOperationException(
                "Refusing to uninstall: this directory is not a verified Patchbay installation. Nothing was deleted. " + reason);
        }

        var info = ReadInstallInfo(installDirectory);
        var dataDirectory = ResolveStored(options.DataDirectory, info, "dataDirectory") ?? options.ResolveDataDirectory();
        var startMenuDirectory = ResolveStored(options.StartMenuDirectory, info, "startMenuDirectory") ?? options.ResolveStartMenuDirectory();
        var desktopDirectory = ResolveStored(options.DesktopDirectory, info, "desktopDirectory") ?? options.ResolveDesktopDirectory();

        progress?.Invoke("Removing shortcuts...");
        TryDeleteFile(Path.Combine(startMenuDirectory, "Patchbay.lnk"));
        try
        {
            if (Directory.Exists(startMenuDirectory) && !Directory.EnumerateFileSystemEntries(startMenuDirectory).Any())
            {
                Directory.Delete(startMenuDirectory);
            }
        }
        catch (IOException)
        {
        }

        if (!string.IsNullOrWhiteSpace(desktopDirectory))
        {
            TryDeleteFile(Path.Combine(desktopDirectory, "Patchbay.lnk"));
        }

        if (!options.NoRegistry)
        {
            progress?.Invoke("Removing uninstall registration...");
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(UninstallRegistryPath, throwOnMissingSubKey: false);
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        if (options.RemoveData)
        {
            progress?.Invoke("Removing user data...");
            RejectRootDirectory(dataDirectory, "data");
            if (Directory.Exists(dataDirectory))
            {
                if (File.Exists(Path.Combine(dataDirectory, DataMarkerFile)))
                {
                    Directory.Delete(dataDirectory, recursive: true);
                }
                else
                {
                    progress?.Invoke("User data was preserved because the folder does not carry the Patchbay data marker.");
                }
            }
        }

        progress?.Invoke("Removing application files...");
        var processPath = Path.GetFullPath(Environment.ProcessPath ?? Application.ExecutablePath);
        var runningInsideInstallDirectory = processPath.StartsWith(installDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        var allRemoved = true;
        var installPrefix = installDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var filesToRemove = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var relative in ReadManifestFileList(installDirectory))
        {
            var full = Path.GetFullPath(Path.Combine(installDirectory, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (full.StartsWith(installPrefix, StringComparison.OrdinalIgnoreCase))
            {
                filesToRemove.Add(full);
            }
        }

        foreach (var name in new[] { "release-manifest.json", InstallInfoFile, "Uninstall.exe" })
        {
            filesToRemove.Add(Path.Combine(installDirectory, name));
        }

        foreach (var file in filesToRemove)
        {
            if (runningInsideInstallDirectory && string.Equals(file, processPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (File.Exists(file))
            {
                allRemoved &= TryDeleteFile(file);
            }
        }

        foreach (var directory in Directory.EnumerateDirectories(installDirectory, "*", SearchOption.AllDirectories).OrderByDescending(path => path.Length))
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory, recursive: false);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        if (!runningInsideInstallDirectory && Directory.Exists(installDirectory) && !Directory.EnumerateFileSystemEntries(installDirectory).Any())
        {
            try
            {
                Directory.Delete(installDirectory, recursive: false);
            }
            catch (IOException)
            {
            }
        }
        else if (runningInsideInstallDirectory && allRemoved)
        {
            var script = Path.Combine(Path.GetTempPath(), "patchbay-uninstall-" + Guid.NewGuid().ToString("N") + ".cmd");
            var commands = "@echo off\r\n" +
                           "ping 127.0.0.1 -n 3 >nul\r\n" +
                           "del /f /q \"" + processPath + "\"\r\n" +
                           "rmdir \"" + installDirectory + "\"\r\n" +
                           "del /f /q \"%~f0\"\r\n";
            File.WriteAllText(script, commands, Encoding.ASCII);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/d /c \"" + script + "\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
            })?.Dispose();
        }

        progress?.Invoke(allRemoved
            ? (options.RemoveData ? "Uninstallation complete." : "Uninstallation complete. User data was preserved.")
            : "Uninstallation completed with some application files still in use or left untouched; no unrelated files were deleted.");
    }

    private static void ExtractZip(byte[] bundle, string destination)
    {
        using var archive = new ZipArchive(new MemoryStream(bundle, writable: false), ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            var relative = entry.FullName.Replace('\\', '/');
            if (relative.EndsWith('/'))
            {
                continue;
            }

            var target = Path.GetFullPath(Path.Combine(destination, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(destination + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Bundle entry escapes the extraction directory: " + entry.FullName);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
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

    public static InstallDirectoryState InspectInstallDirectory(string? installDirectory, out string message)
    {
        message = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(installDirectory))
            {
                message = "Enter an install folder.";
                return InstallDirectoryState.Invalid;
            }

            var full = InstallerOptions.NormalizePath(installDirectory);
            RejectRootDirectory(full, "install");
            if (!Directory.Exists(full))
            {
                message = "Folder does not exist yet and will be created automatically.";
                return InstallDirectoryState.New;
            }

            if (!Directory.EnumerateFileSystemEntries(full).Any())
            {
                message = "Folder is empty; a fresh installation will be created.";
                return InstallDirectoryState.Empty;
            }

            if (IsVerifiedPatchbayInstall(full, out var reason))
            {
                message = "Existing Patchbay installation detected; it will be updated in place without deleting other files.";
                return InstallDirectoryState.ExistingPatchbay;
            }

            message = "Folder exists but is not a Patchbay installation; installation will be refused. " + reason;
            return InstallDirectoryState.Unrelated;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            message = "Invalid folder path: " + exception.Message;
            return InstallDirectoryState.Invalid;
        }
    }

    public static string? FindRegisteredInstallDirectory()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallRegistryPath, writable: false);
            if (key?.GetValue("InstallLocation") is string location && !string.IsNullOrWhiteSpace(location))
            {
                var full = InstallerOptions.NormalizePath(location);
                if (Directory.Exists(full) && IsVerifiedPatchbayInstall(full, out _))
                {
                    return full;
                }
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }

        return null;
    }

    private static bool IsVerifiedPatchbayInstall(string installDirectory, out string reason)
    {
        reason = string.Empty;
        try
        {
            var manifestPath = Path.Combine(installDirectory, "release-manifest.json");
            var desktopPath = GetInstalledExecutablePath(installDirectory);
            var cliPath = Path.Combine(installDirectory, "cli", "patchbay.exe");
            if (!File.Exists(manifestPath) || !File.Exists(desktopPath) || !File.Exists(cliPath))
            {
                reason = "The expected Patchbay host files are incomplete.";
                return false;
            }

            var manifestBytes = File.ReadAllBytes(manifestPath);
            var manifestOffset = manifestBytes.Length >= 3 && manifestBytes[0] == 0xEF && manifestBytes[1] == 0xBB && manifestBytes[2] == 0xBF ? 3 : 0;
            using var manifest = JsonDocument.Parse(manifestBytes.AsMemory(manifestOffset));
            if (!manifest.RootElement.TryGetProperty("product", out var manifestProduct) ||
                !string.Equals(manifestProduct.GetString(), "Patchbay", StringComparison.Ordinal))
            {
                reason = "release-manifest.json does not identify this directory as Patchbay.";
                return false;
            }

            // Existing host executables plus the Patchbay release manifest identify the current program,
            // even if an older build did not write .install.json. Updates add/refresh that marker.
            return true;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            reason = "Cannot verify the installation marker: " + exception.Message;
            return false;
        }
    }

    private static void EnsureInstallAndDataDoNotOverlap(string installDirectory, string dataDirectory)
    {
        var install = Path.GetFullPath(installDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var data = Path.GetFullPath(dataDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (install.StartsWith(data, StringComparison.OrdinalIgnoreCase) || data.StartsWith(install, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The install folder and user data folder must not overlap. Nothing was changed.");
        }
    }

    private static string GetInstalledExecutablePath(string installDirectory)
    {
        var rootExe = Path.Combine(installDirectory, "Patchbay.exe");
        if (File.Exists(rootExe))
        {
            return rootExe;
        }

        // Compatibility with installations made before the host executable moved to the install root.
        return Path.Combine(installDirectory, "desktop", "Patchbay.Desktop.exe");
    }

    private static void StopProcessesRunningFrom(string installDirectory)
    {
        var prefix = installDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var currentProcessId = Environment.ProcessId;
        foreach (var process in System.Diagnostics.Process.GetProcesses())
        {
            try
            {
                if (process.Id == currentProcessId)
                {
                    continue;
                }

                var path = process.MainModule?.FileName;
                if (string.IsNullOrEmpty(path) || !Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                process.CloseMainWindow();
                if (!process.WaitForExit(2500))
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5000);
                }
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private static List<string> ReadManifestFileList(string installDirectory)
    {
        var result = new List<string>();
        try
        {
            var bytes = File.ReadAllBytes(Path.Combine(installDirectory, "release-manifest.json"));
            var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            using var manifest = JsonDocument.Parse(bytes.AsMemory(offset));
            if (manifest.RootElement.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in files.EnumerateArray())
                {
                    if (entry.TryGetProperty("file", out var file) && file.GetString() is { Length: > 0 } relative)
                    {
                        result.Add(relative);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
        }

        return result;
    }

    private static Dictionary<string, string> ReadInstallInfo(string installDirectory)
    {
        try
        {
            var path = Path.Combine(installDirectory, InstallInfoFile);
            if (File.Exists(path))
            {
                return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(path)) ?? new Dictionary<string, string>();
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
        }

        return new Dictionary<string, string>();
    }

    private static string? ResolveStored(string? explicitValue, Dictionary<string, string> info, string key)
    {
        if (!string.IsNullOrWhiteSpace(explicitValue))
        {
            return Path.GetFullPath(explicitValue);
        }

        return info.TryGetValue(key, out var stored) && !string.IsNullOrWhiteSpace(stored) ? Path.GetFullPath(stored) : null;
    }

    private static void CreateShortcut(string linkPath, string targetPath, string workingDirectory)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Script Host is unavailable; cannot create shortcuts.");
        dynamic shell = Activator.CreateInstance(shellType) ?? throw new InvalidOperationException("Cannot create Windows Script Host.");
        try
        {
            dynamic shortcut = shell.CreateShortcut(linkPath);
            try
            {
                shortcut.TargetPath = targetPath;
                shortcut.WorkingDirectory = workingDirectory;
                shortcut.IconLocation = targetPath + ",0";
                shortcut.Description = "Patchbay";
                shortcut.Save();
            }
            finally
            {
                Marshal.FinalReleaseComObject(shortcut);
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }

    private static void RegisterUninstall(string installDirectory, string dataDirectory, string uninstallerPath)
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallRegistryPath, writable: true)
            ?? throw new InvalidOperationException("Cannot create the uninstall registry key.");
        key.SetValue("DisplayName", "Patchbay");
        key.SetValue("DisplayVersion", Version);
        key.SetValue("Publisher", "Patchbay Contributors");
        key.SetValue("InstallLocation", installDirectory);
        key.SetValue("DisplayIcon", GetInstalledExecutablePath(installDirectory) + ",0");
        key.SetValue("UninstallString", "\"" + uninstallerPath + "\" --uninstall");
        key.SetValue("QuietUninstallString", "\"" + uninstallerPath + "\" --uninstall --silent");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        try
        {
            var bytes = Directory.EnumerateFiles(installDirectory, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length);
            key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, bytes / 1024), RegistryValueKind.DWord);
        }
        catch (IOException)
        {
        }
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void RejectRootDirectory(string path, string label)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Refusing to use a drive root as the " + label + " directory.");
        }
    }
}
