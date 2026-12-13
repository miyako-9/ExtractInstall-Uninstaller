using System.Diagnostics;
using Uninstaller.Core;
using Uninstaller.Engine;

namespace Uninstaller.Ui;

// 历史操作面板：以列表展示所有计划（时间/软件/状态/项数/备份目录），替代文件选择对话框完成回滚、打开备份目录与导出报告。
public sealed class HistoryDialog : Form
{
    private readonly PlanService _plans;
    private readonly DataGridView _grid = new();
    private UninstallPlan? _selected;

    public UninstallPlan? SelectedPlan => _selected;

    public HistoryDialog(PlanService plans)
    {
        _plans = plans;
        Text = "历史操作";
        Width = 900;
        Height = 560;
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(720, 420);

        var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8, 8, 8, 8) };
        var rollbackButton = MakeButton("回滚所选", Rollback_Click);
        var reportButton = MakeButton("导出报告", Report_Click);
        var openButton = MakeButton("打开备份目录", Open_Click);
        var closeButton = MakeButton("关闭", (_, _) => DialogResult = DialogResult.Cancel);
        panel.Controls.AddRange([rollbackButton, reportButton, openButton, closeButton]);
        Controls.Add(panel);

        _grid.Dock = DockStyle.Fill;
        _grid.MultiSelect = false;
        _grid.ReadOnly = true;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.AutoGenerateColumns = false;
        _grid.AllowUserToAddRows = false;
        _grid.RowHeadersVisible = false;
        _grid.BackgroundColor = SystemColors.Window;
        _grid.BorderStyle = BorderStyle.None;
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "时间", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 150 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "软件", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 180, MinimumWidth = 120 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "状态", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 80 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "项数", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 60 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "备份目录", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 320, MinimumWidth = 160 });
        _grid.CellDoubleClick += (_, _) => Rollback_Click(this, EventArgs.Empty);
        Controls.Add(_grid);
        Controls.SetChildIndex(_grid, 0);

        LoadPlans();
    }

    private void LoadPlans()
    {
        _grid.Rows.Clear();
        foreach (var path in _plans.ListPlans())
        {
            UninstallPlan plan;
            try { plan = _plans.LoadPlan(path); }
            catch (Exception ex)
            {
                var fail = _grid.Rows.Add("—", Path.GetFileName(path), "读取失败", 0, ex.Message);
                _grid.Rows[fail].Tag = null;
                continue;
            }
            var status = !plan.IsApplied ? "待执行" : plan.RolledBackAt.HasValue ? "已回滚" : "已执行";
            var index = _grid.Rows.Add(plan.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss"), plan.Profile.DisplayName, status, plan.Items.Count, plan.BackupDirectory);
            _grid.Rows[index].Tag = plan;
        }
        if (_grid.Rows.Count > 0) _grid.Rows[0].Selected = true;
    }

    private UninstallPlan? CurrentPlan() =>
        _grid.SelectedRows.Count > 0 && _grid.SelectedRows[0].Tag is UninstallPlan plan ? plan : null;

    private void Rollback_Click(object? sender, EventArgs e)
    {
        var plan = CurrentPlan();
        if (plan is null) { MessageBox.Show(this, "请先选择一个历史计划。", "历史操作", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        try
        {
            _plans.ValidateRollbackEligibility(plan);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "无法回滚", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _selected = plan;
        DialogResult = DialogResult.OK;
        Close();
    }

    private void Open_Click(object? sender, EventArgs e)
    {
        var plan = CurrentPlan();
        if (plan is null) return;
        if (!Directory.Exists(plan.BackupDirectory)) { MessageBox.Show(this, "备份目录已不存在。", "历史操作", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        Process.Start(new ProcessStartInfo("explorer.exe", plan.BackupDirectory) { UseShellExecute = true });
    }

    private void Report_Click(object? sender, EventArgs e)
    {
        var plan = CurrentPlan();
        if (plan is null) { MessageBox.Show(this, "请先选择一个历史计划。", "历史操作", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        using var dialog = new SaveFileDialog
        {
            Title = "导出 Markdown 报告",
            Filter = "Markdown|*.md",
            FileName = $"{plan.OperationId}-报告.md"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        File.WriteAllText(dialog.FileName, PlanReport.ToMarkdown(plan), System.Text.Encoding.UTF8);
        MessageBox.Show(this, $"报告已导出：{dialog.FileName}", "导出完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static Button MakeButton(string text, EventHandler handler)
    {
        var button = new Button { Text = text, AutoSize = true, Margin = new Padding(4, 0, 4, 0), DialogResult = DialogResult.None };
        button.Click += handler;
        return button;
    }
}
