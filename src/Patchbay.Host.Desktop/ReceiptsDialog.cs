using System.Runtime.Versioning;
using Patchbay.Host.Abstractions;
using Patchbay.Host.Core;
using static Patchbay.Localization.Localizer;

namespace Patchbay.Host.Desktop;

[SupportedOSPlatform("windows")]
internal sealed class ReceiptsDialog : Form
{
    private readonly PatchbayHost host;
    private readonly ListView receiptList = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
    private readonly Label detailLabel = new() { Dock = DockStyle.Bottom, Height = 48, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };

    public ReceiptsDialog(PatchbayHost host)
    {
        this.host = host;
        Text = T("Patchbay receipts and rollback", "Patchbay 收据与回滚");
        Font = new Font("Segoe UI", 9F);
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(980, 540);
        MinimumSize = new Size(760, 420);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(10) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(new Label { Text = T("Select a run receipt to inspect or restore its original files.", "选择一条运行收据以查看记录，或把目标文件恢复到原始版本。"), AutoSize = true, Margin = new Padding(0, 0, 0, 6) }, 0, 0);

        receiptList.Columns.Add(T("Run id", "运行 ID"), 260);
        receiptList.Columns.Add(T("Finished (UTC)", "完成时间（UTC）"), 180);
        receiptList.Columns.Add(T("Status", "状态"), 100);
        receiptList.Columns.Add(T("Framework / module", "框架 / 模块"), 280);
        receiptList.Columns.Add(T("Commits", "提交数"), 70);
        receiptList.SelectedIndexChanged += (_, _) => ShowDetail();
        root.Controls.Add(receiptList, 0, 1);
        detailLabel.Text = T("No receipt selected.", "未选择收据。");
        root.Controls.Add(detailLabel, 0, 2);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        var closeButton = new Button { Text = T("Close", "关闭"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var rollbackButton = new Button { Text = T("Rollback Selected", "回滚所选"), AutoSize = true };
        rollbackButton.Click += (_, _) => RollbackSelected();
        var reloadButton = new Button { Text = T("Reload", "重新加载"), AutoSize = true };
        reloadButton.Click += (_, _) => Reload();
        buttons.Controls.Add(closeButton);
        buttons.Controls.Add(rollbackButton);
        buttons.Controls.Add(reloadButton);
        root.Controls.Add(buttons, 0, 3);
        Controls.Add(root);
        CancelButton = closeButton;
        Reload();
    }

    private void Reload()
    {
        receiptList.Items.Clear();
        foreach (var receipt in host.GetReceipts())
        {
            var item = new ListViewItem([receipt.RunId, receipt.FinishedUtc.ToString("yyyy-MM-dd HH:mm:ss"), ReceiptStatusText(receipt.Status.ToString()), receipt.FrameworkId + " " + receipt.FrameworkVersion + " / " + receipt.ModuleId, (receipt.FileCommits?.Count ?? 0).ToString()])
            {
                Tag = receipt,
            };
            receiptList.Items.Add(item);
        }

        detailLabel.Text = receiptList.Items.Count == 0 ? T("No receipts recorded yet.", "还没有记录任何收据。") : T("Select a run receipt to inspect or restore its original files.", "选择一条运行收据以查看记录，或把目标文件恢复到原始版本。");
    }

    private void ShowDetail()
    {
        if (receiptList.SelectedItems.Count == 0 || receiptList.SelectedItems[0].Tag is not RunReceipt receipt)
        {
            detailLabel.Text = T("No receipt selected.", "未选择收据。");
            return;
        }

        detailLabel.Text = F("{0} | {1} | {2} | commits: {3}", "{0} | {1} | {2} | 文件提交数：{3}", receipt.RunId, ReceiptStatusText(receipt.Status.ToString()), receipt.SummaryFromOutcomes(), receipt.FileCommits?.Count ?? 0);
    }

    private void RollbackSelected()
    {
        if (receiptList.SelectedItems.Count == 0 || receiptList.SelectedItems[0].Tag is not RunReceipt receipt)
        {
            MessageBox.Show(this, T("Select a receipt first.", "请先选择一条收据。"), T("Patchbay rollback", "Patchbay 回滚"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (receipt.FileCommits is not { Count: > 0 })
        {
            MessageBox.Show(this, T("This receipt has no host-managed file commits to roll back.", "该收据没有可由宿主回滚的文件提交记录。"), T("Patchbay rollback", "Patchbay 回滚"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var confirm = F("Restore {0} original file(s) from run {1}?\n\nTargets that changed after the recorded patch are refused.", "确定要恢复运行 {1} 记录的 {0} 个原始文件吗？\n\n如果目标在修补之后又被修改，回滚会被拒绝。", receipt.FileCommits.Count, receipt.RunId);
        if (MessageBox.Show(this, confirm, T("Confirm rollback", "确认回滚"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            var outcome = host.Rollback(receipt.RunId);
            MessageBox.Show(this, F("Restored {0} file(s) from verified original backups.", "已从校验过的原始备份恢复 {0} 个文件。", outcome.RestoredFiles), T("Patchbay rollback", "Patchbay 回滚"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            Reload();
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, T("Rollback failed: ", "回滚失败：") + exception.Message, T("Patchbay rollback", "Patchbay 回滚"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static string ReceiptStatusText(string status) => status switch
    {
        "Completed" => T("Completed", "已完成"),
        "AlreadyApplied" => T("AlreadyApplied", "无需重复修补"),
        "NothingToDo" => T("NothingToDo", "无需操作"),
        "Failed" => T("Failed", "失败"),
        "Cancelled" => T("Cancelled", "已取消"),
        _ => status,
    };
}

internal static class ReceiptExtensions
{
    public static string SummaryFromOutcomes(this RunReceipt receipt)
    {
        var outcomes = receipt.Targets;
        if (outcomes.Count == 0)
        {
            return T("no target outcomes", "无目标结果");
        }

        return string.Join(", ", outcomes.GroupBy(target => target.StatusCode).Select(group => group.Count() + " " + group.Key));
    }
}
