namespace Patchbay.Installer;

public sealed class InstallerOptions
{
    public bool Silent { get; set; }
    public bool Uninstall { get; set; }
    public bool NoShortcuts { get; set; }
    public bool NoRegistry { get; set; }
    public bool NoLaunch { get; set; }
    public bool RemoveData { get; set; }
    public string? InstallDirectory { get; set; }
    public string? DataDirectory { get; set; }
    public string? StartMenuDirectory { get; set; }
    public string? DesktopDirectory { get; set; }

    public static string DefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Patchbay");

    public static string DefaultDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Patchbay", "data");

    public static string DefaultStartMenuDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Start Menu", "Programs", "Patchbay");

    public static string DefaultDesktopDirectory =>
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    public string ResolveInstallDirectory()
    {
        if (!string.IsNullOrWhiteSpace(InstallDirectory))
        {
            return NormalizePath(InstallDirectory);
        }

        // If a previous Patchbay installation is registered, default to updating that location.
        var existing = InstallerEngine.FindRegisteredInstallDirectory();
        return existing ?? NormalizePath(DefaultInstallDirectory);
    }

    public string ResolveDataDirectory() => NormalizePath(DataDirectory ?? DefaultDataDirectory);
    public string ResolveStartMenuDirectory() => NormalizePath(StartMenuDirectory ?? DefaultStartMenuDirectory);
    public string ResolveDesktopDirectory() => string.IsNullOrWhiteSpace(DesktopDirectory) ? Path.GetFullPath(DefaultDesktopDirectory) : NormalizePath(DesktopDirectory);

    public static string NormalizePath(string value)
    {
        var trimmed = value.Trim().Trim('"').Trim();
        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(trimmed));
    }
}
