using System.Runtime.Versioning;
using Patchbay.Host.Abstractions;
using Patchbay.Host.Core;
using static Patchbay.Localization.Localizer;

namespace Patchbay.Host.Desktop;

[SupportedOSPlatform("windows")]
internal sealed class ManageDialog : Form
{
    private readonly PatchbayHost host;
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    private readonly ListView frameworkList = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, ShowItemToolTips = true };
    private readonly ComboBox frameworkCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 520 };
    private readonly ListView moduleList = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, ShowItemToolTips = true };
    private readonly Label moduleInfoLabel = new() { AutoSize = true, MaximumSize = new Size(1000, 0), Margin = new Padding(0, 6, 0, 2) };
    private readonly Label appsLabel = new() { AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
    private readonly CheckedListBox appsList = new() { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
    private readonly ComboBox languageCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly Label statusLabel = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button addFrameworkButton = new() { Text = T("Add Framework...", "添加框架..."), AutoSize = true };
    private readonly Button removeFrameworkButton = new() { Text = T("Remove Selected Framework", "删除所选框架"), AutoSize = true };
    private readonly Button addModuleButton = new() { Text = T("Add Software Modules...", "添加软件模块（可多选）..."), AutoSize = true };
    private readonly Button removeModuleButton = new() { Text = T("Remove Selected Software Module", "移除所选软件模块"), AutoSize = true };
    private readonly Button closeButton = new() { Text = T("Close", "关闭"), AutoSize = true };
    private bool busy;
    private bool suppressComboEvents;
    private bool suppressAppEvents;
    private bool suppressLanguageEvents;
    private ModuleProbeResult? selectedProbe;
    private string? lastFrameworkDirectory;
    private string? lastModuleDirectory;

    public ManageDialog(PatchbayHost host)
    {
        this.host = host;
        Text = T("Patchbay Management", "Patchbay 管理");
        try
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        }
        catch (ArgumentException)
        {
            Icon = SystemIcons.Application;
        }

        Font = new Font("Segoe UI", 9F);
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1120, 700);
        MinimumSize = new Size(960, 600);
        MinimizeBox = false;

        BuildUi();
        closeButton.Click += (_, _) => Close();
        addFrameworkButton.Click += async (_, _) => await RunBusyAsync(AddFrameworkAsync);
        removeFrameworkButton.Click += async (_, _) => await RunBusyAsync(RemoveFrameworkAsync);
        addModuleButton.Click += async (_, _) => await RunBusyAsync(AddModuleAsync);
        removeModuleButton.Click += async (_, _) => await RunBusyAsync(RemoveModuleAsync);
        frameworkCombo.SelectedIndexChanged += async (_, _) =>
        {
            if (!suppressComboEvents)
            {
                await RunBusyAsync(ReloadModulesAsync);
            }
        };
        moduleList.SelectedIndexChanged += (_, _) => ShowSelectedModule();
        appsList.ItemCheck += OnAppItemCheck;
        suppressLanguageEvents = true;
        languageCombo.Items.Add(new LanguageChoice("en", "English"));
        languageCombo.Items.Add(new LanguageChoice("zh-CN", "简体中文"));
        for (var i = 0; i < languageCombo.Items.Count; i++)
        {
            if (string.Equals(((LanguageChoice)languageCombo.Items[i]!).Code, host.Ui.Language, StringComparison.OrdinalIgnoreCase))
            {
                languageCombo.SelectedIndex = i;
                break;
            }
        }

        if (languageCombo.SelectedIndex < 0)
        {
            languageCombo.SelectedIndex = 0;
        }

        suppressLanguageEvents = false;
        languageCombo.SelectedIndexChanged += (_, _) => OnLanguageChanged();
        Shown += async (_, _) => await RunBusyAsync(ReloadFrameworksAsync);
    }

    public bool Changed { get; private set; }

    public bool LanguageChanged { get; private set; }

    public bool IsBusy => busy;

    public int FrameworkCount => frameworkList.Items.Count;

    public int ModuleCount => moduleList.Items.Count;

    internal void SelectModulesTab() => tabs.SelectedIndex = 1;

    internal void SelectModuleForSmoke(int index)
    {
        if (index >= 0 && index < moduleList.Items.Count)
        {
            moduleList.Items[index].Selected = true;
            moduleList.Items[index].EnsureVisible();
            ShowSelectedModule();
        }
    }

    private FrameworkPackage? CurrentFramework => (frameworkCombo.SelectedItem as FrameworkChoice)?.Info.Package;

    private void BuildUi()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(10) };
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(tabs, 0, 0);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(statusLabel, 0, 0);
        var languagePanel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(6, 0, 12, 0) };
        languagePanel.Controls.Add(new Label { Text = T("Language:", "语言："), AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        languagePanel.Controls.Add(languageCombo);
        bottom.Controls.Add(languagePanel, 1, 0);
        bottom.Controls.Add(closeButton, 2, 0);
        root.Controls.Add(bottom, 0, 1);
        Controls.Add(root);

        tabs.TabPages.Add(BuildFrameworkTab());
        tabs.TabPages.Add(BuildModuleTab());
    }

    private TabPage BuildFrameworkTab()
    {
        var tab = new TabPage(T("Frameworks", "框架")) { Padding = new Padding(8) };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label { Text = T("Installed framework packages. Click Add Framework... and select a framework.json manifest; the containing package directory is installed automatically.", "已安装的框架包。点击“添加框架...”并选择 framework.json 清单文件，将自动安装该清单所在的框架包目录。"), AutoSize = true, Margin = new Padding(0, 0, 0, 6) }, 0, 0);
        frameworkList.Columns.Add(T("Status", "状态"), 130);
        frameworkList.Columns.Add(T("Framework", "框架"), 280);
        frameworkList.Columns.Add(T("Version", "版本"), 80);
        frameworkList.Columns.Add(T("Platform", "平台"), 80);
        frameworkList.Columns.Add(T("Installed path", "安装路径"), 430);
        layout.Controls.Add(frameworkList, 0, 1);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        buttons.Controls.Add(addFrameworkButton);
        buttons.Controls.Add(removeFrameworkButton);
        layout.Controls.Add(buttons, 0, 2);
        tab.Controls.Add(layout);
        return tab;
    }

    private TabPage BuildModuleTab()
    {
        var tab = new TabPage(T("Software Modules", "软件模块")) { Padding = new Padding(8) };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
        top.Controls.Add(new Label { Text = T("Framework:", "框架："), AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        top.Controls.Add(frameworkCombo);
        layout.Controls.Add(top, 0, 0);

        moduleList.Columns.Add(T("Status", "状态"), 90);
        moduleList.Columns.Add(T("Software module (software-yyyyMMdd)", "软件模块（软件名-yyyyMMdd）"), 235);
        moduleList.Columns.Add(T("Platform", "平台"), 75);
        moduleList.Columns.Add(T("Supported software & versions", "支持软件与版本"), 470);
        moduleList.Columns.Add(T("Detail", "详情"), 130);
        layout.Controls.Add(moduleList, 0, 1);
        layout.Controls.Add(moduleInfoLabel, 0, 2);
        layout.Controls.Add(appsLabel, 0, 3);
        layout.Controls.Add(appsList, 0, 4);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        buttons.Controls.Add(addModuleButton);
        buttons.Controls.Add(removeModuleButton);
        layout.Controls.Add(buttons, 0, 5);
        tab.Controls.Add(layout);
        return tab;
    }

    private async Task RunBusyAsync(Func<Task> action)
    {
        if (busy)
        {
            return;
        }

        busy = true;
        SetBusy(true);
        try
        {
            await action();
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or TrustStoreException or FrameworkRejectedException or ArgumentException)
        {
            statusLabel.Text = T("ERROR: ", "错误：") + exception.Message;
            MessageBox.Show(this, exception.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            busy = false;
            SetBusy(false);
        }
    }

    private void SetBusy(bool value)
    {
        addFrameworkButton.Enabled = !value;
        removeFrameworkButton.Enabled = !value;
        addModuleButton.Enabled = !value;
        removeModuleButton.Enabled = !value;
        frameworkCombo.Enabled = !value;
        appsList.Enabled = !value && selectedProbe?.Package is not null;
        closeButton.Enabled = !value;
        UseWaitCursor = value;
    }

    private async Task ReloadFrameworksAsync()
    {
        var infos = await Task.Run(() => host.GetFrameworks());
        frameworkList.BeginUpdate();
        frameworkList.Items.Clear();
        foreach (var info in infos)
        {
            var package = info.Package;
            var item = new ListViewItem(package is null
                ? [T("INVALID", "无效"), Path.GetFileName(info.Directory), "", "", info.Directory]
                : [TrustText(package.Trust.Level), $"{package.Manifest.DisplayName} ({package.Manifest.Id})", package.Manifest.Version, package.Manifest.Platform, info.Directory])
            {
                Tag = info,
                ToolTipText = package is null ? info.Error : info.Directory,
            };
            frameworkList.Items.Add(item);
        }

        frameworkList.EndUpdate();

        var previousPath = (frameworkCombo.SelectedItem as FrameworkChoice)?.Info.Package?.RootPath;
        suppressComboEvents = true;
        frameworkCombo.BeginUpdate();
        frameworkCombo.Items.Clear();
        foreach (var info in infos.Where(info => info.Package is not null))
        {
            frameworkCombo.Items.Add(new FrameworkChoice(info));
        }

        if (frameworkCombo.Items.Count > 0)
        {
            var selected = 0;
            for (var i = 0; i < frameworkCombo.Items.Count; i++)
            {
                if (previousPath is not null && string.Equals(((FrameworkChoice)frameworkCombo.Items[i]!).Info.Package!.RootPath, previousPath, StringComparison.OrdinalIgnoreCase))
                {
                    selected = i;
                    break;
                }
            }

            frameworkCombo.SelectedIndex = selected;
        }

        frameworkCombo.EndUpdate();
        suppressComboEvents = false;
        await ReloadModulesAsync();
    }

    private async Task ReloadModulesAsync()
    {
        moduleList.BeginUpdate();
        moduleList.Items.Clear();
        moduleList.EndUpdate();
        selectedProbe = null;
        suppressAppEvents = true;
        appsList.Items.Clear();
        suppressAppEvents = false;
        appsList.Enabled = false;
        moduleInfoLabel.Text = string.Empty;
        appsLabel.Text = string.Empty;

        var framework = CurrentFramework;
        if (framework is null)
        {
            statusLabel.Text = T("No valid framework installed.", "尚未安装有效的框架。");
            return;
        }

        var probes = await Task.Run(async () => await host.ProbeModulesAsync(framework, admit: true).ConfigureAwait(false));
        moduleList.BeginUpdate();
        foreach (var probe in probes)
        {
            var support = probe.Package is null ? string.Empty : SupportedAppsText(probe.Package.Manifest);
            var detail = probe.Admitted ? string.Empty : probe.Detail;
            var item = new ListViewItem([StatusText(probe.Status), probe.ModuleId, probe.Package?.Manifest.TargetPlatform ?? "?", support, detail])
            {
                Tag = probe,
                ForeColor = probe.Admitted ? Color.FromArgb(22, 104, 76) : Color.FromArgb(157, 66, 20),
                ToolTipText = string.IsNullOrEmpty(detail) ? support : support + Environment.NewLine + detail,
            };
            moduleList.Items.Add(item);
        }

        moduleList.EndUpdate();
        if (moduleList.Items.Count > 0)
        {
            moduleList.Items[0].Selected = true;
        }

        ShowSelectedModule();
            statusLabel.Text = F("Framework {0}: {1} software module(s).", "框架 {0}：共 {1} 个软件模块。", framework.Manifest.Id, probes.Count);
    }

    private void ShowSelectedModule()
    {
        suppressAppEvents = true;
        appsList.BeginUpdate();
        appsList.Items.Clear();
        selectedProbe = moduleList.SelectedItems.Count > 0 ? moduleList.SelectedItems[0].Tag as ModuleProbeResult : null;
        var framework = CurrentFramework;
        if (selectedProbe?.Package is not null && framework is not null)
        {
            var manifest = selectedProbe.Package.Manifest;
            var preference = host.Preferences.GetEnabledApps(framework.Manifest.Id, manifest.TargetPlatform, manifest.Id);
            moduleInfoLabel.Text = F("Supported software and versions: {0}", "支持软件与版本：{0}", SupportedAppsText(manifest));
            foreach (var app in manifest.Apps)
            {
                var builds = app.Builds is { Count: > 0 } ? "  [" + string.Join(", ", app.Builds) + "]" : string.Empty;
                var index = appsList.Items.Add(new AppChoice(app.Id, app.Name + builds));
                appsList.SetItemChecked(index, preference is null || preference.Contains(app.Id));
            }

            appsLabel.Text = T("Check the applications this software module should apply to. Unchecked applications are ignored by discovery, patching and monitoring.", "勾选该软件模块需要应用的软件。未勾选的软件不会出现在探测结果中，也不会被修补或自动监控处理。");
            appsList.Enabled = !busy;
        }
        else
        {
            moduleInfoLabel.Text = selectedProbe is null ? T("Select a software module to inspect supported software.", "请选择一个软件模块以查看支持的软件。") : T("This software module package is missing or invalid.", "该软件模块包缺失或无效。");
            appsLabel.Text = string.Empty;
            appsList.Enabled = false;
        }

        appsList.EndUpdate();
        suppressAppEvents = false;
    }

    private void OnAppItemCheck(object? sender, ItemCheckEventArgs e)
    {
        if (suppressAppEvents)
        {
            return;
        }

        try
        {
            BeginInvoke(new Action(SaveAppSelection));
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void OnLanguageChanged()
    {
        if (suppressLanguageEvents || languageCombo.SelectedItem is not LanguageChoice choice)
        {
            return;
        }

        if (string.Equals(choice.Code, host.Ui.Language, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        host.Ui.SetLanguage(choice.Code);
        Configure(choice.Code);
        LanguageChanged = true;
        Changed = true;
        DialogResult = DialogResult.OK;
        Close();
    }

    private void SaveAppSelection()
    {
        var framework = CurrentFramework;
        var probe = selectedProbe;
        if (framework is null || probe?.Package is null)
        {
            return;
        }

        var enabled = appsList.CheckedItems.Cast<object>().OfType<AppChoice>().Select(choice => choice.Id).ToArray();
        host.Preferences.SetEnabledApps(framework.Manifest.Id, probe.Package.Manifest.TargetPlatform, probe.ModuleId, enabled);
        Changed = true;
        statusLabel.Text = F("Saved application selection for {0}: {1} application(s) enabled.", "已保存 {0} 的应用选择：启用 {1} 个软件。", probe.ModuleId, enabled.Length);
    }

    private async Task AddFrameworkAsync()
    {
        using var dialog = new OpenFileDialog
        {
            Title = T("Add Framework — select a .pbfw package (or framework.json)", "添加框架 — 选择 .pbfw 框架包（或 framework.json）"),
            Filter = T("Patchbay framework package (*.pbfw)|*.pbfw|Archive package (*.zip)|*.zip|Legacy framework.json manifest|framework.json|All files (*.*)|*.*", "Patchbay 框架包 (*.pbfw)|*.pbfw|压缩包 (*.zip)|*.zip|旧版 framework.json 清单|framework.json|所有文件 (*.*)|*.*"),
            CheckFileExists = true,
            Multiselect = false,
            RestoreDirectory = true,
            InitialDirectory = lastFrameworkDirectory ?? FindInitialPackageDirectory("frameworks", "*" + PackageArchive.FrameworkExtension),
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var selectedFile = dialog.FileName;
        var fileName = Path.GetFileName(selectedFile);
        string source;
        if (string.Equals(fileName, "framework.json", StringComparison.OrdinalIgnoreCase))
        {
            source = Path.GetDirectoryName(selectedFile) ?? throw new InvalidOperationException(T("The selected framework manifest has no parent directory.", "所选框架清单没有父目录。"));
        }
        else if (Path.GetExtension(selectedFile).Equals(PackageArchive.FrameworkExtension, StringComparison.OrdinalIgnoreCase) ||
                 Path.GetExtension(selectedFile).Equals(PackageArchive.LegacyArchiveExtension, StringComparison.OrdinalIgnoreCase))
        {
            source = selectedFile;
        }
        else
        {
            throw new InvalidOperationException(T("Please select a .pbfw framework package (or a legacy framework.json manifest).", "请选择 .pbfw 框架包（或旧版 framework.json 清单）。"));
        }

        lastFrameworkDirectory = Path.GetDirectoryName(selectedFile) ?? throw new InvalidOperationException(T("The selected framework package has no parent directory.", "所选框架包没有父目录。"));
        var package = await Task.Run(() => host.InstallFramework(source));
        Changed = true;
        await ReloadFrameworksAsync();
        statusLabel.Text = F("Installed framework {0} {1} [{2}] (trust: {3}).", "已安装框架 {0} {1} [{2}]（信任：{3}）。", package.Manifest.Id, package.Manifest.Version, package.Manifest.Platform, TrustText(package.Trust.Level));
    }

    private async Task RemoveFrameworkAsync()
    {
        if (frameworkList.SelectedItems.Count == 0 || frameworkList.SelectedItems[0].Tag is not InstalledFrameworkInfo info)
        {
            statusLabel.Text = T("Select a framework first.", "请先选择一个框架。");
            return;
        }

        if (info.Package is null)
        {
            statusLabel.Text = T("Invalid framework directories cannot be removed here.", "无效的框架目录不能在这里删除。");
            return;
        }

        var manifest = info.Package.Manifest;
            var confirm = F("Remove framework {0} {1} [{2}] and all of its installed software modules?", "确定删除框架 {0} {1} [{2}] 及其所有已安装软件模块吗？", manifest.Id, manifest.Version, manifest.Platform);
        if (MessageBox.Show(this, confirm, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        var removed = await Task.Run(() => host.RemoveFramework(manifest.Id, manifest.Version, manifest.Platform));
        Changed = true;
        await ReloadFrameworksAsync();
        statusLabel.Text = F("Removed {0} framework package(s).", "已移除 {0} 个框架包。", removed);
    }

    private async Task AddModuleAsync()
    {
        using var dialog = new OpenFileDialog
        {
            Title = T("Add Software Modules — select one or more .pbmd packages (or module.json)", "添加软件模块 — 可一次选择多个 .pbmd 软件模块包（或 module.json）"),
            Filter = T("Patchbay software module package (*.pbmd)|*.pbmd|Archive package (*.zip)|*.zip|Legacy module.json manifest|module.json|All files (*.*)|*.*", "Patchbay 软件模块包 (*.pbmd)|*.pbmd|压缩包 (*.zip)|*.zip|旧版 module.json 清单|module.json|所有文件 (*.*)|*.*"),
            CheckFileExists = true,
            Multiselect = true,
            RestoreDirectory = true,
            InitialDirectory = lastModuleDirectory ?? FindInitialPackageDirectory("modules", "*" + PackageArchive.ModuleExtension),
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var selectedFiles = dialog.FileNames;
        if (selectedFiles.Length == 0)
        {
            return;
        }

        var firstDirectory = Path.GetDirectoryName(selectedFiles[0]);
        if (!string.IsNullOrEmpty(firstDirectory))
        {
            lastModuleDirectory = firstDirectory;
        }

        // Install every selected package independently. Invalid files are reported without undoing
        // earlier successful imports, so one bad selection cannot discard the rest of the batch.
        var outcomes = await Task.Run(() => host.InstallModules(selectedFiles));
        var installed = outcomes.Where(outcome => outcome.Succeeded).Select(outcome => outcome.Package!).ToList();
        var failures = outcomes.Where(outcome => !outcome.Succeeded).ToList();
        if (installed.Count > 0)
        {
            Changed = true;
        }

        await ReloadFrameworksAsync();
        var focus = installed.LastOrDefault();
        if (focus is not null)
        {
            var choice = frameworkCombo.Items.Cast<FrameworkChoice>().FirstOrDefault(item => string.Equals(item.Info.Package!.Manifest.Id, focus.Manifest.Requires.Framework.Id, StringComparison.Ordinal));
            if (choice is not null && !ReferenceEquals(frameworkCombo.SelectedItem, choice))
            {
                suppressComboEvents = true;
                frameworkCombo.SelectedItem = choice;
                suppressComboEvents = false;
                await ReloadModulesAsync();
            }

            var installedItem = moduleList.Items.Cast<ListViewItem>().FirstOrDefault(item => string.Equals(((ModuleProbeResult)item.Tag!).ModuleId, focus.Manifest.Id, StringComparison.Ordinal));
            if (installedItem is not null)
            {
                installedItem.Selected = true;
                installedItem.EnsureVisible();
                ShowSelectedModule();
            }
        }

        if (failures.Count == 0 && installed.Count == 1)
        {
            var module = installed[0];
            statusLabel.Text = F("Installed software module {0} for {1} [{2}] (trust: {3}).", "已安装软件模块 {0}（框架 {1}，目标架构 {2}，信任：{3}）。", module.Manifest.Id, module.Manifest.Requires.Framework.Id, module.Manifest.TargetPlatform, TrustText(module.Trust.Level));
            return;
        }

        if (failures.Count == 0)
        {
            statusLabel.Text = F("Installed {0} software modules.", "已安装 {0} 个软件模块。", installed.Count);
            return;
        }

        var summary = F("Import finished: {0} of {1} selected module(s) installed; {2} failed.", "导入完成：所选 {1} 个模块中成功 {0} 个，失败 {2} 个。", installed.Count, outcomes.Count, failures.Count);
        statusLabel.Text = summary;
        var details = string.Join(Environment.NewLine, failures.Select(failure => $"{Path.GetFileName(failure.Source)}: {failure.Error}"));
        MessageBox.Show(this, summary + Environment.NewLine + Environment.NewLine + details, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private async Task RemoveModuleAsync()
    {
        var probe = selectedProbe;
        var framework = CurrentFramework;
        if (probe is null || framework is null)
        {
            statusLabel.Text = T("Select a software module first.", "请先选择一个软件模块。");
            return;
        }

            var confirm = F("Remove software module {0} from framework {1}?", "确定从框架 {1} 移除软件模块 {0} 吗？", probe.ModuleId, framework.Manifest.Id);
        if (MessageBox.Show(this, confirm, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        var platform = probe.Package?.Manifest.TargetPlatform;
        var removed = await Task.Run(() => host.RemoveModule(probe.ModuleId, framework.Manifest.Id, platform));
        if (platform is not null)
        {
            host.Preferences.Clear(framework.Manifest.Id, platform, probe.ModuleId);
        }

        Changed = true;
        await ReloadModulesAsync();
            statusLabel.Text = F("Removed {0} software module package(s).", "已移除 {0} 个软件模块包。", removed);
    }

    private static string SupportedAppsText(ModuleManifest manifest) =>
        string.Join(T("; ", "；"), manifest.Apps.Select(app =>
            app.Builds is { Count: > 0 } ? $"{app.Name} — {string.Join(", ", app.Builds)}" : app.Name));

    private static string FindInitialPackageDirectory(string leaf, string packagePattern)
    {
        var bundled = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", leaf));
        if (!Directory.Exists(bundled))
        {
            return string.Empty;
        }

        var nativePackage = Directory.EnumerateFiles(bundled, packagePattern, SearchOption.AllDirectories).FirstOrDefault();
        if (nativePackage is not null)
        {
            return Path.GetDirectoryName(nativePackage)!;
        }

        var manifest = leaf == "frameworks" ? "framework.json" : "module.json";
        var first = Directory.EnumerateFiles(bundled, manifest, SearchOption.AllDirectories).FirstOrDefault();
        return first is null ? bundled : Path.GetDirectoryName(first)!;
    }

    private static string TrustText(TrustLevel level) => level switch
    {
        TrustLevel.FirstParty => T("FirstParty", "第一方受信"),
        TrustLevel.CommunitySigned => T("CommunitySigned", "社区已签名"),
        TrustLevel.LocalUnsigned => T("LocalUnsigned", "未签名开发版"),
        _ => T("Untrusted", "未受信"),
    };

    private static string StatusText(string status) => status switch
    {
        "admitted" => T("admitted", "已准入"),
        "rejected-by-framework" => T("rejected-by-framework", "被框架拒绝"),
        "rejected-package" => T("rejected-package", "包校验失败"),
        "admission-mismatch" => T("admission-mismatch", "准入凭条不匹配"),
        "out-of-scope" => T("out-of-scope", "超出框架范围"),
        "incompatible-framework" => T("incompatible-framework", "框架不兼容"),
        "incompatible-platform" => T("incompatible-platform", "架构不兼容"),
        _ => status,
    };

    private sealed class FrameworkChoice(InstalledFrameworkInfo info)
    {
        public InstalledFrameworkInfo Info { get; } = info;

        public override string ToString()
        {
            var manifest = Info.Package!.Manifest;
            return $"{manifest.DisplayName} ({manifest.Id}) {manifest.Version} [{manifest.Platform}] ({TrustText(Info.Package.Trust.Level)})";
        }
    }

    private sealed class AppChoice(string id, string label)
    {
        public string Id { get; } = id;

        public override string ToString() => label;
    }

    private sealed class LanguageChoice(string code, string label)
    {
        public string Code { get; } = code;

        public override string ToString() => label;
    }
}
