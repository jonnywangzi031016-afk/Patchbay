using System.Runtime.Versioning;
using Patchbay.Host.Core;
using Patchbay.Localization;
using static Patchbay.Localization.Localizer;

[assembly: SupportedOSPlatform("windows")]

namespace Patchbay.Host.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try
        {
            string? smokeOutput = null;
            string? smokeManageOutput = null;
            var smokeScan = false;
            string? initialData = null;
            string? languageOverride = null;
            var allowUnsigned = true;
            for (var i = 0; i < args.Length; i++)
            {
                if (args[i] == "--smoke-test" && i + 1 < args.Length)
                {
                    smokeOutput = args[++i];
                }
                else if (args[i] == "--smoke-manage" && i + 1 < args.Length)
                {
                    smokeManageOutput = args[++i];
                }
                else if (args[i] == "--smoke-scan")
                {
                    smokeScan = true;
                }
                else if (args[i] == "--data" && i + 1 < args.Length)
                {
                    initialData = args[++i];
                }
                else if (args[i] == "--allow-unsigned-dev")
                {
                    allowUnsigned = true;
                }
                else if (args[i] == "--lang" && i + 1 < args.Length)
                {
                    languageOverride = args[++i];
                }
            }

            var dataDirectory = string.IsNullOrWhiteSpace(initialData)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Patchbay", "data")
                : Path.GetFullPath(initialData);
            if (smokeOutput is not null || smokeManageOutput is not null)
            {
                Configure(languageOverride ?? new UiPreferences(dataDirectory).Language);
                using var form = new MainForm(smokeOutput, dataDirectory, allowUnsigned);
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-20000, -20000);
                form.Show();
                PumpUntil(() => !form.IsBusy && form.ModuleCount > 0, 10000);
                if (smokeScan)
                {
                    var scanTask = form.ScanForSmokeAsync();
                    PumpUntil(() => scanTask.IsCompleted && !form.IsBusy, 20000);
                }

                if (smokeOutput is not null)
                {
                    using var bitmap = new Bitmap(form.Width, form.Height);
                    form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
                    bitmap.Save(Path.GetFullPath(smokeOutput), System.Drawing.Imaging.ImageFormat.Png);
                }

                if (smokeManageOutput is not null)
                {
                    var host = form.HostInstance ?? throw new InvalidOperationException("Host was not initialized.");
                    using var manage = new ManageDialog(host)
                    {
                        ShowInTaskbar = false,
                        StartPosition = FormStartPosition.Manual,
                        Location = new Point(-20000, -20000),
                    };
                    manage.Show();
                    manage.SelectModulesTab();
                    PumpUntil(() => !manage.IsBusy && manage.ModuleCount > 0, 10000);
                    manage.SelectModuleForSmoke(manage.ModuleCount - 1);
                    Application.DoEvents();
                    using var manageBitmap = new Bitmap(manage.Width, manage.Height);
                    manage.DrawToBitmap(manageBitmap, new Rectangle(0, 0, manage.Width, manage.Height));
                    manageBitmap.Save(Path.GetFullPath(smokeManageOutput), System.Drawing.Imaging.ImageFormat.Png);
                }

                return 0;
            }

            while (true)
            {
                Configure(languageOverride ?? new UiPreferences(dataDirectory).Language);
                using var form = new MainForm(smokeOutput, dataDirectory, allowUnsigned);
                Application.Run(form);
                if (!form.RestartRequested)
                {
                    return 0;
                }
            }
        }
        catch (Exception exception)
        {
            if (!args.Contains("--smoke-test", StringComparer.Ordinal))
            {
                MessageBox.Show(exception.Message, T("Patchbay startup failed", "Patchbay 启动失败"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            return 1;
        }
    }

    private static void PumpUntil(Func<bool> ready, int timeoutMilliseconds)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMilliseconds)
        {
            Application.DoEvents();
            if (ready())
            {
                Application.DoEvents();
                return;
            }

            Thread.Sleep(25);
        }

        Application.DoEvents();
    }
}
