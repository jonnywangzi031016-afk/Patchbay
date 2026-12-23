using System.Diagnostics;
using System.Runtime.Versioning;

namespace Patchbay.Installer;

[SupportedOSPlatform("windows")]
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Length >= 2 && args[0] == "--smoke-ui")
        {
            using var preview = new InstallerForm(new InstallerOptions())
            {
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-20000, -20000),
            };
            preview.Show();
            Application.DoEvents();
            using var bitmap = new Bitmap(preview.Width, preview.Height);
            preview.DrawToBitmap(bitmap, new Rectangle(0, 0, preview.Width, preview.Height));
            bitmap.Save(Path.GetFullPath(args[1]), System.Drawing.Imaging.ImageFormat.Png);
            preview.Close();
            return 0;
        }

        var options = Parse(args);
        try
        {
            if (options.Uninstall)
            {
                return RunUninstall(options);
            }

            if (options.Silent)
            {
                InstallerEngine.Install(options);
                if (!options.NoLaunch)
                {
                    LaunchApp(options.ResolveInstallDirectory());
                }

                return 0;
            }

            Application.Run(new InstallerForm(options));
            return 0;
        }
        catch (Exception exception)
        {
            if (options.Silent)
            {
                WriteSilentError(exception);
            }
            else
            {
                MessageBox.Show(exception.Message, "Patchbay Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            return 1;
        }
    }

    private static int RunUninstall(InstallerOptions options)
    {
        var installDirectory = options.ResolveInstallDirectory();
        var dataDirectory = options.DataDirectory ?? ReadStoredDataDirectory(installDirectory) ?? InstallerOptions.DefaultDataDirectory;
        if (!options.Silent)
        {
            var note = options.RemoveData
                ? "Application files and user data in:\n" + dataDirectory + "\nwill be removed."
                : "Application files will be removed. User data in:\n" + dataDirectory + "\nwill be preserved.";
            if (MessageBox.Show("Uninstall Patchbay?\n\n" + note, "Patchbay Uninstall", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return 0;
            }
        }

        InstallerEngine.Uninstall(options);
        if (!options.Silent)
        {
            MessageBox.Show(options.RemoveData ? "Patchbay has been removed, including user data." : "Patchbay has been removed. User data was preserved.", "Patchbay Uninstall", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        return 0;
    }

    private static string? ReadStoredDataDirectory(string installDirectory)
    {
        try
        {
            var path = Path.Combine(installDirectory, ".install.json");
            if (File.Exists(path))
            {
                var info = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(path));
                if (info is not null && info.TryGetValue("dataDirectory", out var data) && !string.IsNullOrWhiteSpace(data))
                {
                    return Path.GetFullPath(data);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static void LaunchApp(string installDirectory)
    {
        var target = Path.Combine(installDirectory, "desktop", "Patchbay.Desktop.exe");
        if (File.Exists(target))
        {
            Process.Start(new ProcessStartInfo { FileName = target, WorkingDirectory = Path.GetDirectoryName(target)!, UseShellExecute = true })?.Dispose();
        }
    }

    private static InstallerOptions Parse(string[] args)
    {
        var options = new InstallerOptions();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--silent":
                    options.Silent = true;
                    break;
                case "--uninstall":
                    options.Uninstall = true;
                    break;
                case "--no-shortcuts":
                    options.NoShortcuts = true;
                    break;
                case "--no-registry":
                    options.NoRegistry = true;
                    break;
                case "--no-launch":
                    options.NoLaunch = true;
                    break;
                case "--remove-data":
                    options.RemoveData = true;
                    break;
                case "--install-dir" when i + 1 < args.Length:
                    options.InstallDirectory = args[++i];
                    break;
                case "--data-dir" when i + 1 < args.Length:
                    options.DataDirectory = args[++i];
                    break;
                case "--start-menu-dir" when i + 1 < args.Length:
                    options.StartMenuDirectory = args[++i];
                    break;
                case "--desktop-dir" when i + 1 < args.Length:
                    options.DesktopDirectory = args[++i];
                    break;
            }
        }

        return options;
    }

    private static void WriteSilentError(Exception exception)
    {
        try
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "PatchbaySetup-error.log"), exception.ToString());
        }
        catch (IOException)
        {
        }
    }
}
