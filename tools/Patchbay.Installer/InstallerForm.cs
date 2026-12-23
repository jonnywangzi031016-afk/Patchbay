using System.Diagnostics;
using System.Runtime.Versioning;

namespace Patchbay.Installer;

[SupportedOSPlatform("windows")]
internal sealed class InstallerForm : Form
{
    private readonly InstallerOptions baseOptions;
    private readonly TextBox installBox = new() { Dock = DockStyle.Fill, Text = InstallerOptions.DefaultInstallDirectory };
    private readonly Label installStateLabel = new() { AutoSize = true, MaximumSize = new Size(640, 0), Margin = new Padding(0, 3, 0, 0) };
    private readonly CheckBox desktopCheck = new() { Text = "Create a desktop shortcut", AutoSize = true, Checked = true };
    private readonly Button installButton = new() { Text = "Install", AutoSize = true };
    private readonly Button cancelButton = new() { Text = "Cancel", AutoSize = true };
    private readonly Button browseButton = new() { Text = "Browse...", AutoSize = true };
    private readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, Visible = false, Height = 16 };
    private readonly Label statusLabel = new() { AutoSize = true, Text = "Ready to install.", Margin = new Padding(0, 4, 0, 0) };

    public InstallerForm(InstallerOptions options)
    {
        baseOptions = options;
        installBox.Text = baseOptions.ResolveInstallDirectory();
        Text = "Patchbay Setup";
        Font = new Font("Segoe UI", 9F);
        BackColor = Color.White;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(700, 500);
        try
        {
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        }
        catch (ArgumentException)
        {
            Icon = SystemIcons.Application;
        }

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(22, 18, 22, 16) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var header = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 0, 0, 10) };
        try
        {
            using var largeIcon = new Icon(Icon!, new Size(56, 56));
            header.Controls.Add(new PictureBox { Image = largeIcon.ToBitmap(), Size = new Size(64, 64), SizeMode = PictureBoxSizeMode.CenterImage, Margin = new Padding(0, 0, 12, 0) });
        }
        catch (ArgumentException)
        {
        }

        var headingPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        headingPanel.Controls.Add(new Label { Text = "Patchbay " + InstallerEngine.Version + " Setup", AutoSize = true, Font = new Font("Segoe UI Semibold", 17F), Margin = new Padding(0, 2, 0, 2) });
        headingPanel.Controls.Add(new Label { Text = "Install Patchbay for the current Windows user.", AutoSize = true, ForeColor = Color.FromArgb(70, 80, 95), Margin = new Padding(1, 0, 0, 0) });
        header.Controls.Add(headingPanel);
        root.Controls.Add(header, 0, 0);

        root.Controls.Add(new Label
        {
            Text = "Patchbay installs only its own host files and shortcuts. Existing non-empty folders that are not a verified previous Patchbay installation are refused; nothing is deleted.",
            AutoSize = true,
            MaximumSize = new Size(640, 0),
            Margin = new Padding(0, 0, 0, 14),
        }, 0, 1);

        var installRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2, AutoSize = true, Margin = new Padding(0, 0, 0, 8) };
        installRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        installRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        installRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        installRow.Controls.Add(new Label { Text = "Install folder:", AutoSize = true, Margin = new Padding(0, 6, 0, 0) }, 0, 0);
        installRow.Controls.Add(installBox, 1, 0);
        installRow.Controls.Add(browseButton, 2, 0);
        installRow.Controls.Add(installStateLabel, 0, 1);
        installRow.SetColumnSpan(installStateLabel, 3);
        root.Controls.Add(installRow, 0, 2);

        var dataRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 0, 0, 8) };
        dataRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        dataRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        dataRow.Controls.Add(new Label { Text = "User data folder:", AutoSize = true, Margin = new Padding(0, 6, 0, 0) }, 0, 0);
        dataRow.Controls.Add(new TextBox { Dock = DockStyle.Fill, ReadOnly = true, BackColor = Color.FromArgb(245, 247, 250), Text = baseOptions.DataDirectory ?? InstallerOptions.DefaultDataDirectory }, 1, 0);
        root.Controls.Add(dataRow, 0, 3);

        root.Controls.Add(new Label
        {
            Text = "The installer does not include frameworks or modules. Existing data, preferences and receipts in this folder are preserved; add framework/module packages separately from Manage...",
            AutoSize = true,
            MaximumSize = new Size(640, 0),
            ForeColor = Color.FromArgb(70, 80, 95),
            Margin = new Padding(0, 0, 0, 10),
        }, 0, 4);
        root.Controls.Add(desktopCheck, 0, 5);

        var progressPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoSize = true, Margin = new Padding(0, 0, 0, 8) };
        progressPanel.Controls.Add(progress, 0, 0);
        progressPanel.Controls.Add(statusLabel, 0, 1);
        root.Controls.Add(progressPanel, 0, 6);

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0) };
        buttons.Controls.Add(cancelButton);
        buttons.Controls.Add(installButton);
        root.Controls.Add(buttons, 0, 7);
        Controls.Add(root);
        AcceptButton = installButton;
        CancelButton = cancelButton;

        browseButton.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "Choose the Patchbay install folder", UseDescriptionForTitle = true, SelectedPath = installBox.Text };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                installBox.Text = dialog.SelectedPath;
            }
        };
        cancelButton.Click += (_, _) => Close();
        installButton.Click += async (_, _) => await InstallAsync();
        installBox.TextChanged += (_, _) => UpdateInstallState();
        UpdateInstallState();
    }

    private void UpdateInstallState()
    {
        var state = InstallerEngine.InspectInstallDirectory(installBox.Text, out var message);
        installStateLabel.Text = message;
        installStateLabel.ForeColor = state switch
        {
            InstallerEngine.InstallDirectoryState.New => Color.FromArgb(22, 104, 76),
            InstallerEngine.InstallDirectoryState.Empty => Color.FromArgb(22, 104, 76),
            InstallerEngine.InstallDirectoryState.ExistingPatchbay => Color.FromArgb(30, 90, 160),
            InstallerEngine.InstallDirectoryState.Unrelated => Color.FromArgb(180, 95, 15),
            _ => Color.FromArgb(170, 40, 40),
        };
    }

    private async Task InstallAsync()
    {
        installButton.Enabled = false;
        cancelButton.Enabled = false;
        browseButton.Enabled = false;
        installBox.Enabled = false;
        desktopCheck.Enabled = false;
        progress.Visible = true;
        statusLabel.Text = "Preparing installation...";
        var options = new InstallerOptions
        {
            InstallDirectory = installBox.Text.Trim(),
            DataDirectory = baseOptions.DataDirectory,
            StartMenuDirectory = baseOptions.StartMenuDirectory,
            DesktopDirectory = baseOptions.DesktopDirectory,
            NoRegistry = baseOptions.NoRegistry,
        };
        try
        {
            await Task.Run(() => InstallerEngine.Install(options, message => Report(message)));
            progress.Style = ProgressBarStyle.Blocks;
            progress.Value = progress.Maximum;
            statusLabel.Text = "Installation complete.";
            var target = Path.Combine(options.ResolveInstallDirectory(), "desktop", "Patchbay.Desktop.exe");
            var launch = MessageBox.Show(this, "Patchbay has been installed.\n\nLaunch Patchbay now?", "Patchbay Setup", MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1);
            if (launch == DialogResult.Yes && File.Exists(target))
            {
                Process.Start(new ProcessStartInfo { FileName = target, WorkingDirectory = Path.GetDirectoryName(target)!, UseShellExecute = true })?.Dispose();
            }

            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException)
        {
            progress.Visible = false;
            statusLabel.Text = "Installation failed.";
            MessageBox.Show(this, exception.Message, "Patchbay Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            installButton.Enabled = true;
            cancelButton.Enabled = true;
            browseButton.Enabled = true;
            installBox.Enabled = true;
            desktopCheck.Enabled = true;
        }
    }

    private void Report(string message)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        try
        {
            BeginInvoke(() => statusLabel.Text = message);
        }
        catch (InvalidOperationException)
        {
        }
    }
}
