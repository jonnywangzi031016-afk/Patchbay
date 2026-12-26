using System.Runtime.Versioning;
using System.Text;
using Patchbay.Host.Abstractions;
using Patchbay.Host.Core;
using Patchbay.Localization;
using static Patchbay.Localization.Localizer;

namespace Patchbay.Host.Desktop;

[SupportedOSPlatform("windows")]
internal sealed class MainForm : Form
{
    private readonly string dataDirectory;
    private readonly CheckBox unsignedCheck = new() { Text = T("Allow unsigned dev packages", "允许未签名的开发包"), AutoSize = true };
    private readonly Button refreshButton = new() { Text = T("Refresh", "刷新"), AutoSize = true };
    private readonly Button manageButton = new() { Text = T("Manage...", "管理..."), AutoSize = true };
    private readonly Button scanButton = new() { Text = T("Scan", "扫描"), AutoSize = true };
    private readonly Button patchButton = new() { Text = T("Patch Checked", "修补所选"), AutoSize = true };
    private readonly Button receiptsButton = new() { Text = T("Receipts && Rollback...", "收据与回滚..."), AutoSize = true };
    private readonly CheckBox allowExperimental = new() { Text = T("Allow experimental profiles", "允许实验性配置"), AutoSize = true };
    private readonly CheckBox allowStructural = new() { Text = T("Allow structural anchor relocation", "允许锚点结构化重定位"), AutoSize = true };
    private readonly CheckBox monitorCheck = new() { Text = T("Monitor && auto-patch (2 stable scans)", "监控并自动修补（连续两次稳定）"), AutoSize = true };
    private readonly System.Windows.Forms.Timer monitorTimer = new() { Interval = 15000 };
    private readonly DataGridView modulesGrid = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        AutoGenerateColumns = false,
        BackgroundColor = Color.White,
        BorderStyle = BorderStyle.FixedSingle,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        MultiSelect = false,
        RowHeadersVisible = false,
        AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
        ShowCellToolTips = true,
    };
    private readonly ListView targetsView = new() { Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, HideSelection = false, ShowItemToolTips = true };
    private readonly TextBox rootsBox = new() { Width = 520, Text = DefaultTargetFolder() };
    private readonly Button chooseRootButton = new() { Text = T("Choose Folder...", "选择文件夹..."), AutoSize = true };
    private readonly TextBox logBox = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, BackColor = Color.FromArgb(24, 28, 38), ForeColor = Color.FromArgb(220, 228, 245), Font = new Font("Consolas", 9F) };
    private readonly List<ModuleEntry> installedModules = [];
    private readonly List<TargetEntry> scanResults = [];
    private readonly Dictionary<string, WatchService> watchServices = new(StringComparer.Ordinal);
    private string? watchConfigurationKey;
    private string? lastLoggedDataDirectory;
    private PatchbayHost host;
    private bool busy;

    public bool IsBusy => busy;

    public int ModuleCount => modulesGrid.Rows.Count;

    internal bool RestartRequested { get; private set; }

    internal PatchbayHost? HostInstance => host;

    public MainForm(string? smokeOutput = null, string? initialDataDirectory = null, bool allowUnsigned = true)
    {
        dataDirectory = string.IsNullOrWhiteSpace(initialDataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Patchbay", "data")
            : Path.GetFullPath(initialDataDirectory);

        unsignedCheck.Checked = allowUnsigned;
        Text = "Patchbay";
        Icon = LoadAppIcon();
        Font = new Font("Segoe UI", 9F);
        BackColor = Color.White;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1320, 900);
        MinimumSize = new Size(1040, 720);
        host = CreateHost();
        BuildUi();
        WireEvents();
        Shown += async (_, _) => await RefreshAsync();
    }

    private static string DefaultTargetFolder()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return programFiles.Length > 0 ? programFiles : string.Empty;
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            return System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        }
        catch (ArgumentException)
        {
            return SystemIcons.Application;
        }
    }

    private string[] DiscoveryRoots()
    {
        var visible = rootsBox.Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(path => Path.GetFullPath(path))
            .Where(Directory.Exists);
        return visible.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private PatchbayHost CreateHost() => new(new HostOptions
    {
        DataDirectory = dataDirectory,
        AllowUnsignedDev = unsignedCheck.Checked,
        WorkerAssemblyPath = Environment.GetEnvironmentVariable("PATCHBAY_WORKER_PATH"),
    });

    private void BuildUi()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(10) };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 170));

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true, Margin = new Padding(0, 0, 0, 6) };
        toolbar.Controls.Add(unsignedCheck);
        toolbar.Controls.Add(refreshButton);
        toolbar.Controls.Add(manageButton);
        root.Controls.Add(toolbar, 0, 0);

        var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 46));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 54));

        content.Controls.Add(new Label { Text = T("Installed software modules and supported software", "已安装软件模块与支持软件"), AutoSize = true, Font = new Font("Segoe UI Semibold", 10F), Margin = new Padding(0, 0, 0, 4) }, 0, 0);
        modulesGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Framework", HeaderText = T("Framework", "框架"), AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 18, MinimumWidth = 130 });
        modulesGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Status", HeaderText = T("Status", "状态"), AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 90 });
        modulesGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Module", HeaderText = T("Software module (software-yyyyMMdd)", "软件模块（软件名-yyyyMMdd）"), AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 235 });
        modulesGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Platform", HeaderText = T("Platform", "平台"), AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 70 });
        modulesGrid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Supported",
            HeaderText = T("Supported software & versions", "支持软件与版本"),
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 56,
            MinimumWidth = 380,
            DefaultCellStyle = new DataGridViewCellStyle { WrapMode = DataGridViewTriState.True },
        });
        content.Controls.Add(modulesGrid, 0, 1);

        content.Controls.Add(new Label { Text = T("Scan results", "扫描结果"), AutoSize = true, Font = new Font("Segoe UI Semibold", 10F), Margin = new Padding(0, 10, 0, 4) }, 0, 2);
        targetsView.Columns.Add(T("Status", "状态"), 125);
        targetsView.Columns.Add(T("Software", "软件"), 210);
        targetsView.Columns.Add(T("Version", "版本"), 150);
        targetsView.Columns.Add(T("Software module", "软件模块"), 190);
        targetsView.Columns.Add(T("Path", "路径"), 540);
        content.Controls.Add(targetsView, 0, 3);
        root.Controls.Add(content, 0, 1);

        var rootsRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        rootsRow.Controls.Add(new Label { Text = T("Folder path:", "文件夹路径："), AutoSize = true, Margin = new Padding(0, 7, 4, 0) });
        rootsRow.Controls.Add(rootsBox);
        rootsRow.Controls.Add(chooseRootButton);
        rootsRow.Controls.Add(scanButton);
        root.Controls.Add(rootsRow, 0, 2);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
        actions.Controls.Add(allowExperimental);
        actions.Controls.Add(allowStructural);
        actions.Controls.Add(monitorCheck);
        actions.Controls.Add(patchButton);
        actions.Controls.Add(receiptsButton);
        root.Controls.Add(actions, 0, 3);
        root.Controls.Add(logBox, 0, 4);
        Controls.Add(root);
        patchButton.Enabled = false;
    }

    private void WireEvents()
    {
        refreshButton.Click += async (_, _) => await RefreshAsync();
        manageButton.Click += async (_, _) => await OpenManageAsync();
        chooseRootButton.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = T("Choose the target application folder to scan", "选择要扫描的目标软件文件夹"),
                UseDescriptionForTitle = true,
                SelectedPath = rootsBox.Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(Directory.Exists) ?? string.Empty,
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                rootsBox.Text = dialog.SelectedPath;
                watchServices.Clear();
                watchConfigurationKey = null;
                Log(F("Folder path selected: {0}", "已选择文件夹路径：{0}", dialog.SelectedPath));
            }
        };
        scanButton.Click += async (_, _) => await RunUiAsync(T("Scanning", "正在扫描"), ScanCoreAsync);
        patchButton.Click += async (_, _) => await RunUiAsync(T("Patching targets", "正在修补目标"), PatchCheckedAsync);
        receiptsButton.Click += (_, _) => OpenReceipts();
        monitorCheck.CheckedChanged += (_, _) =>
        {
            watchServices.Clear();
            watchConfigurationKey = null;
            if (monitorCheck.Checked)
            {
                monitorTimer.Start();
                Log(T("Automatic monitoring enabled (scan every 15 seconds; eligible targets need two identical scans; desktop runs with apply enabled).", "已开启自动监控（每 15 秒扫描一次；可修补目标需连续两次哈希一致后自动应用）。"));
            }
            else
            {
                monitorTimer.Stop();
                Log(T("Automatic monitoring disabled.", "已关闭自动监控。"));
            }
        };
        monitorTimer.Tick += async (_, _) => await MonitorTickAsync();
    }

    private async Task RefreshAsync()
    {
        await RunUiAsync(T("Refreshing software modules", "正在刷新软件模块"), () => RefreshCoreAsync(clearTargets: true));
    }

    internal Task ScanForSmokeAsync() => RunUiAsync(T("Scanning", "正在扫描"), ScanCoreAsync);

    private async Task RefreshCoreAsync(bool clearTargets)
    {
        host = CreateHost();
        if (!string.Equals(lastLoggedDataDirectory, host.DataDirectory, StringComparison.OrdinalIgnoreCase))
        {
            lastLoggedDataDirectory = host.DataDirectory;
            Log(F("Data directory: {0}", "数据目录：{0}", host.DataDirectory));
        }

        watchServices.Clear();
        watchConfigurationKey = null;
        var frameworks = await Task.Run(() => host.GetFrameworks());
        var rows = new List<(FrameworkPackage Framework, ModuleProbeResult Probe)>();
        installedModules.Clear();
        foreach (var info in frameworks.OrderBy(info => info.Directory, StringComparer.OrdinalIgnoreCase))
        {
            if (info.Package is null)
            {
                Log(F("INVALID framework at {0}: {1}", "无效的框架（{0}）：{1}", info.Directory, info.Error));
                continue;
            }

            var framework = info.Package;
            var probes = await Task.Run(async () => await host.ProbeModulesAsync(framework, admit: true).ConfigureAwait(false));
            foreach (var probe in probes)
            {
                rows.Add((framework, probe));
                if (probe.Admitted && probe.Package is not null)
                {
                    installedModules.Add(new ModuleEntry(framework, probe.Package));
                }
            }
        }

        modulesGrid.SuspendLayout();
        modulesGrid.Rows.Clear();
        foreach (var (framework, probe) in rows.OrderBy(row => row.Framework.Manifest.Id, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Probe.ModuleId, StringComparer.OrdinalIgnoreCase))
        {
            var support = probe.Package is null ? probe.Detail : SupportedAppsText(probe.Package.Manifest);
            var index = modulesGrid.Rows.Add(framework.Manifest.DisplayName, StatusText(probe.Status), probe.ModuleId, probe.Package?.Manifest.TargetPlatform ?? "?", support);
            var row = modulesGrid.Rows[index];
            row.DefaultCellStyle.ForeColor = probe.Admitted ? Color.FromArgb(22, 104, 76) : Color.FromArgb(157, 66, 20);
            row.Cells["Framework"].ToolTipText = $"{framework.Manifest.Id} {framework.Manifest.Version} [{framework.Manifest.Platform}]";
            row.Cells["Supported"].ToolTipText = probe.Package is null ? probe.Detail : support;
        }

        modulesGrid.ResumeLayout();
        if (clearTargets)
        {
            targetsView.Items.Clear();
            scanResults.Clear();
        }

        var admitted = rows.Count(row => row.Probe.Admitted);
        Log(F("Loaded {0} framework(s), {1} software module(s), {2} admitted.", "已加载 {0} 个框架，共 {1} 个软件模块，其中 {2} 个已准入。", frameworks.Count, rows.Count, admitted));
    }

    private async Task ScanCoreAsync()
    {
        if (installedModules.Count == 0)
        {
            Log(T("No admitted software modules are installed. Use Manage... to add a framework and software modules.", "没有已准入的软件模块。请通过“管理...”添加框架和软件模块。"));
            return;
        }

        var roots = DiscoveryRoots();
        if (roots.Length == 0)
        {
            Log(T("Folder path does not exist or is empty.", "文件夹路径不存在或为空。"));
            return;
        }

        var options = CurrentOptions();
        targetsView.BeginUpdate();
        targetsView.Items.Clear();
        scanResults.Clear();
        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in installedModules)
            {
                var discovered = await Task.Run(async () => await host.DiscoverAsync(entry.Framework, entry.Module, roots, false, options).ConfigureAwait(false));
                foreach (var target in discovered)
                {
                    var key = target.Target.Kind + "|" + Path.GetFullPath(target.Target.Locator);
                    if (!seen.Add(key))
                    {
                        continue;
                    }

                    scanResults.Add(new TargetEntry(entry.Framework, entry.Module, target));
                    var appName = ResolveAppName(entry.Module, target.AppId);
                    var item = new ListViewItem([StatusText(target.StatusCode), appName, target.AppVersion ?? "", entry.Module.Manifest.Id, target.Target.Locator])
                    {
                        Tag = scanResults[^1],
                        Checked = target.Eligible,
                        ForeColor = target.Eligible ? Color.FromArgb(22, 104, 76) : target.StatusCode == "patched" ? Color.FromArgb(90, 90, 90) : Color.FromArgb(157, 66, 20),
                        ToolTipText = target.Detail,
                    };
                    targetsView.Items.Add(item);
                }
            }
        }
        finally
        {
            targetsView.EndUpdate();
        }

        Log(F("Scan found {0} target(s): {1}.", "扫描到 {0} 个目标：{1}。", scanResults.Count,
            string.Join(", ", scanResults.GroupBy(entry => entry.Target.StatusCode).Select(group => group.Count() + " " + StatusText(group.Key)))));
    }

    private Dictionary<string, string> CurrentOptions()
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        if (allowExperimental.Checked)
        {
            options["allowExperimental"] = "true";
        }

        if (allowStructural.Checked)
        {
            options["allowStructural"] = "true";
        }

        return options;
    }

    private async Task PatchCheckedAsync()
    {
        var checkedEntries = targetsView.CheckedItems.Cast<ListViewItem>()
            .Select(item => item.Tag as TargetEntry)
            .Where(entry => entry is not null && entry.Target.Eligible)
            .Select(entry => entry!)
            .ToList();
        if (checkedEntries.Count == 0)
        {
            Log(T("No eligible targets are checked.", "没有勾选可修补的目标。"));
            return;
        }

        var options = CurrentOptions();
        var planned = new List<(FrameworkPackage Framework, ModulePackage Module, List<TargetRef> Targets, ExecutionPlan Plan)>();
        foreach (var group in checkedEntries.GroupBy(entry => ModuleKey(entry.Framework, entry.Module), StringComparer.Ordinal))
        {
            var first = group.First();
            var targetRefs = group.Select(entry => new TargetRef(entry.Target.Target.Kind, entry.Target.Target.Locator)).ToList();
            var plan = await Task.Run(async () => await host.PlanAsync(first.Framework, first.Module, targetRefs, options).ConfigureAwait(false));
            planned.Add((first.Framework, first.Module, targetRefs, plan));
        }

        var previewText = new StringBuilder();
        foreach (var item in planned)
        {
            previewText.AppendLine(F("{0}: {1} | Assurance: {2} | Risk: {3} | Steps: {4}",
                "{0}：{1}｜保证等级：{2}｜风险：{3}｜步骤数：{4}",
                item.Module.Manifest.Id, item.Plan.Summary, AssuranceText(item.Plan.Assurance), RiskText(item.Plan.Risk), item.Plan.Steps.Count));
        }

        previewText.AppendLine();
        previewText.Append(T("Apply all planned software modules?", "是否应用以上所有软件模块的计划？"));
        if (MessageBox.Show(this, previewText.ToString(), T("Review Patchbay plan", "审阅 Patchbay 计划"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            Log(T("Patch cancelled before applying.", "已取消，未作任何修改。"));
            return;
        }

        foreach (var item in planned)
        {
            var moduleLabel = item.Module.Manifest.Id;
            var outcome = await host.RunAsync(item.Framework, item.Module, item.Targets, options, progress =>
            {
                Log($"[{moduleLabel}] [{progress.Phase}] {progress.Message}" + (progress.Total > 0 ? $" ({progress.Index}/{progress.Total})" : string.Empty));
            });
            var result = outcome.Result!;
            Log(F("[{0}] Result: {1} - {2}", "[{0}] 结果：{1} - {2}", moduleLabel, StatusText(result.Status.ToString()), result.Summary));
            foreach (var target in result.Targets)
            {
                Log($"  {StatusText(target.StatusCode)}: {target.Target.Locator}" + (string.IsNullOrEmpty(target.Detail) ? string.Empty : " - " + target.Detail));
            }

            if (outcome.RunId is not null)
            {
                Log(F("Receipt {0} saved. Use Receipts & Rollback to restore originals.", "收据 {0} 已保存。可通过“收据与回滚”恢复原始文件。", outcome.RunId));
            }
        }

        await RefreshCoreAsync(clearTargets: false);
        if (scanResults.Count > 0 || targetsView.Items.Count > 0)
        {
            await ScanCoreAsync();
        }
    }

    private async Task MonitorTickAsync()
    {
        if (busy || !monitorCheck.Checked || installedModules.Count == 0)
        {
            return;
        }

        var roots = DiscoveryRoots();
        if (roots.Length == 0)
        {
            return;
        }

        var options = CurrentOptions();
        var configurationKey = string.Join("|", new[]
        {
            host.DataDirectory,
            string.Join(";", roots),
            string.Join(",", options.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value)),
        });
        if (!string.Equals(watchConfigurationKey, configurationKey, StringComparison.Ordinal))
        {
            watchServices.Clear();
            watchConfigurationKey = configurationKey;
        }

        var entries = installedModules.ToList();
        await RunUiAsync(T("Monitoring scan", "正在执行监控扫描"), async () =>
        {
            var totalTargets = 0;
            var totalStable = 0;
            var applied = false;
            foreach (var entry in entries)
            {
                var key = ModuleKey(entry.Framework, entry.Module);
                if (!watchServices.TryGetValue(key, out var watch))
                {
                    watch = new WatchService(host, entry.Framework.Manifest.Id, entry.Module.Manifest.Id, roots, entry.Module.Manifest.TargetPlatform, false, options, apply: true);
                    watchServices[key] = watch;
                }

                var result = await Task.Run(async () => await watch.RunCycleAsync().ConfigureAwait(false));
                totalTargets += result.Targets.Count;
                totalStable += result.StableTargets.Count;
                if (result.Result is not null)
                {
                    applied = true;
                    Log(F("[{0}] Auto-patch: {1} - {2}", "[{0}] 自动修补：{1} - {2}", entry.Module.Manifest.Id, StatusText(result.Result.Status.ToString()), result.Result.Summary));
                    if (result.RunId is not null)
                    {
                        Log(F("Receipt {0} saved. Use Receipts & Rollback to restore originals.", "收据 {0} 已保存。可通过“收据与回滚”恢复原始文件。", result.RunId));
                    }
                }
            }

        Log(F("Monitor cycle: {0} software module(s), {1} target(s), {2} stable target(s).", "监控周期：{0} 个软件模块，{1} 个目标，其中 {2} 个已连续两次一致。", entries.Count, totalTargets, totalStable));
            if (applied)
            {
                await RefreshCoreAsync(clearTargets: false);
                await ScanCoreAsync();
            }
        });
    }

    private async Task OpenManageAsync()
    {
        if (busy)
        {
            return;
        }

        try
        {
            host = CreateHost();
            using var dialog = new ManageDialog(host);
            busy = true;
            SetBusyUi(true);
            try
            {
                dialog.ShowDialog(this);
            }
            finally
            {
                busy = false;
                SetBusyUi(false);
            }

            if (dialog.LanguageChanged)
            {
                RestartRequested = true;
                Close();
                return;
            }

            if (dialog.Changed)
            {
                await RefreshAsync();
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or TrustStoreException)
        {
            Log(T("ERROR: ", "错误：") + exception.Message);
        }
    }

    private void OpenReceipts()
    {
        try
        {
            using var dialog = new ReceiptsDialog(host);
            dialog.ShowDialog(this);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException)
        {
            Log(T("Receipts: ", "收据：") + exception.Message);
        }
    }

    private async Task RunUiAsync(string action, Func<Task> work)
    {
        if (busy)
        {
            return;
        }

        busy = true;
        SetBusyUi(true);
        Log(action + "...");
        try
        {
            await work();
        }
        catch (Exception exception) when (exception is FrameworkRejectedException or IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or TrustStoreException or ArgumentException)
        {
            Log(T("ERROR: ", "错误：") + exception.Message);
        }
        finally
        {
            busy = false;
            SetBusyUi(false);
        }
    }

    private void SetBusyUi(bool value)
    {
        foreach (var control in new Control[] { refreshButton, manageButton, chooseRootButton, scanButton, receiptsButton, modulesGrid, targetsView, unsignedCheck, allowExperimental, allowStructural, monitorCheck, rootsBox })
        {
            control.Enabled = !value;
        }

        patchButton.Enabled = !value && installedModules.Count > 0;
        UseWaitCursor = value;
    }

    private void Log(string message)
    {
        if (IsDisposed || Disposing || !IsHandleCreated)
        {
            return;
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(() => Log(message));
            }
            catch (InvalidOperationException)
            {
            }

            return;
        }

        var line = DateTime.Now.ToString("HH:mm:ss") + "  " + message + Environment.NewLine;
        if (logBox.TextLength > 300000)
        {
            logBox.Text = logBox.Text[^150000..];
        }

        logBox.AppendText(line);
    }

    private static string ModuleKey(FrameworkPackage framework, ModulePackage module) =>
        framework.Manifest.Id + "|" + framework.Manifest.Platform + "|" + module.Manifest.Id + "|" + module.Manifest.TargetPlatform;

    private static string ResolveAppName(ModulePackage module, string? appId) =>
        string.IsNullOrEmpty(appId) ? string.Empty : module.Manifest.Apps.FirstOrDefault(app => string.Equals(app.Id, appId, StringComparison.OrdinalIgnoreCase))?.Name ?? appId;

    private static string SupportedAppsText(ModuleManifest manifest) =>
        string.Join(T("; ", "；"), manifest.Apps.Select(app =>
            app.Builds is { Count: > 0 } ? $"{app.Name} — {string.Join(", ", app.Builds)}" : app.Name));

    private static string StatusText(string status) => status switch
    {
        "admitted" => T("admitted", "已准入"),
        "rejected-by-framework" => T("rejected-by-framework", "被框架拒绝"),
        "rejected-package" => T("rejected-package", "包校验失败"),
        "admission-mismatch" => T("admission-mismatch", "准入凭条不匹配"),
        "out-of-scope" => T("out-of-scope", "超出框架范围"),
        "incompatible-framework" => T("incompatible-framework", "框架不兼容"),
        "incompatible-platform" => T("incompatible-platform", "架构不兼容"),
        "incompatible" => T("incompatible", "不兼容"),
        "candidate" => T("candidate", "候选"),
        "ready" => T("ready", "就绪"),
        "patched" => T("patched", "已修补"),
        "relocated" => T("relocated", "已重定位"),
        "already-applied" => T("already-applied", "无需重复修补"),
        "needs-review" => T("needs-review", "需审阅"),
        "unsupported" => T("unsupported", "不支持"),
        "beta-candidate" => T("beta-candidate", "测试版候选"),
        "experimental-candidate" => T("experimental-candidate", "实验性候选"),
        "adaptive-candidate" => T("adaptive-candidate", "自适应候选"),
        "ambiguous-profile" => T("ambiguous-profile", "配置冲突"),
        "unreadable" => T("unreadable", "无法读取"),
        "failed" => T("failed", "失败"),
        "cancelled" => T("cancelled", "已取消"),
        "completed" => T("completed", "已完成"),
        "nothing-to-do" => T("nothing-to-do", "无需操作"),
        "Completed" => T("Completed", "已完成"),
        "AlreadyApplied" => T("AlreadyApplied", "无需重复修补"),
        "NothingToDo" => T("NothingToDo", "无需操作"),
        "Failed" => T("Failed", "失败"),
        "Cancelled" => T("Cancelled", "已取消"),
        "already original" => T("already original", "已是原始文件"),
        "already patched" => T("already patched", "已是修补状态"),
        "restored" => T("restored", "已恢复"),
        _ => status,
    };

    private static string AssuranceText(PlanAssurance assurance) => assurance switch
    {
        PlanAssurance.Exact => T("Exact (complete output hash)", "精确（完整输出哈希）"),
        _ => T("Structural (runtime unverified)", "结构验证（运行时未验证）"),
    };

    private static string RiskText(RiskLevel risk) => risk switch
    {
        RiskLevel.Low => T("Low", "低"),
        RiskLevel.Medium => T("Medium", "中"),
        _ => T("High", "高"),
    };

    private sealed record ModuleEntry(FrameworkPackage Framework, ModulePackage Module);

    private sealed record TargetEntry(FrameworkPackage Framework, ModulePackage Module, DiscoveredTarget Target);
}
