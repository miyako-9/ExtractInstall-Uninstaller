using System.Diagnostics;
using Uninstaller.Core;
using Uninstaller.Engine;

namespace Uninstaller.Ui;

public partial class Form1 : Form
{
    private readonly PlanService _plans = new();
    private readonly DataGridView _candidates = new();
    private readonly DataGridView _residuals = new();
    private readonly TextBox _details = new();
    private readonly Label _status = new();
    private readonly Label _residualHint = new();
    private readonly CheckBox _stopProcesses = new();
    private readonly ComboBox _candidateFilter = new();
    private readonly TextBox _search = new();
    private readonly List<Button> _actionButtons = [];
    private CandidateScanResult? _scanResult;
    private UninstallPlan? _plan;
    private readonly List<UninstallPlan> _plansBatch = [];
    private bool _busy;

    public Form1()
    {
        InitializeComponent();
        Font = new Font("Microsoft YaHei UI", 9F);
        Text = "解压软件卸载工具 v1.0-rc2.4 - 证据链清理";
        Width = 1320;
        Height = 840;
        MinimumSize = new Size(1180, 720);
        StartPosition = FormStartPosition.CenterScreen;
        BuildInterface();
    }

    private void BuildInterface()
    {
        var toolbar = new TableLayoutPanel { Dock = DockStyle.Top, Height = 92, Padding = new Padding(8, 6, 8, 4), ColumnCount = 1, RowCount = 2 };
        toolbar.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        toolbar.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        buttons.Controls.Add(MakeButton("扫描候选", Scan_Click));
        buttons.Controls.Add(MakeButton("选择软件目录", Browse_Click));
        buttons.Controls.Add(MakeButton("生成清理计划", Plan_Click));
        buttons.Controls.Add(MakeButton("备份并清理勾选项", Execute_Click));
        buttons.Controls.Add(MakeButton("回滚历史操作", Rollback_Click));
        buttons.Controls.Add(MakeButton("导出报告", ExportReport_Click));
        buttons.Controls.Add(MakeButton("打开备份目录", OpenData_Click));
        buttons.Controls.Add(MakeButton("使用说明", Help_Click));
        buttons.Controls.Add(MakeButton("检查更新", Update_Click));
        toolbar.Controls.Add(buttons, 0, 0);

        var options = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        _stopProcesses.Text = "清理前结束该软件进程";
        _stopProcesses.AutoSize = true;
        _stopProcesses.Margin = new Padding(4, 9, 12, 3);
        options.Controls.Add(_stopProcesses);
        options.Controls.Add(new Label { Text = "筛选：", AutoSize = true, Margin = new Padding(4, 10, 2, 3) });
        _candidateFilter.DropDownStyle = ComboBoxStyle.DropDownList;
        _candidateFilter.Width = 200;
        _candidateFilter.Items.AddRange(["默认候选（应用/游戏）", "全部候选", "仅高置信度", "开发工具/运行时", "驱动/安装包", "低置信度/组件", "安装域存疑"]);
        _candidateFilter.SelectedIndex = 0;
        _candidateFilter.Margin = new Padding(2, 6, 12, 3);
        _candidateFilter.SelectedIndexChanged += (_, _) => PopulateCandidates();
        options.Controls.Add(_candidateFilter);
        options.Controls.Add(new Label { Text = "搜索：", AutoSize = true, Margin = new Padding(4, 10, 2, 3) });
        _search.Width = 240;
        _search.Margin = new Padding(2, 6, 3, 3);
        _search.PlaceholderText = "名称 / 路径 / 发布者";
        _search.TextChanged += (_, _) => PopulateCandidates();
        options.Controls.Add(_search);
        toolbar.Controls.Add(options, 0, 1);
        Controls.Add(toolbar);

        _details.Dock = DockStyle.Bottom;
        _details.Height = 175;
        _details.Multiline = true;
        _details.ReadOnly = true;
        _details.ScrollBars = ScrollBars.Vertical;
        _details.BackColor = SystemColors.Window;
        _details.BorderStyle = BorderStyle.FixedSingle;
        _details.Font = new Font("Microsoft YaHei UI", 9F);
        Controls.Add(_details);

        _status.Dock = DockStyle.Bottom;
        _status.Height = 68;
        _status.Padding = new Padding(10, 6, 10, 6);
        _status.BackColor = SystemColors.ControlLight;
        _status.BorderStyle = BorderStyle.FixedSingle;
        _status.Text = "就绪。默认仅扫描和生成计划，不会删除任何内容。";
        Controls.Add(_status);

        var split = new SplitContainer { Dock = DockStyle.Fill };
        split.Panel1.Controls.Add(MakeGridPanel(_candidates, "候选软件（安装版已自动排除）"));
        split.Panel2.Controls.Add(MakeGridPanel(_residuals, "残留清单（勾选后才会备份清理）"));
        Controls.Add(split);
        split.BringToFront();
        // 分隔比例必须在窗体完成布局后设置，否则控件默认尺寸下 SplitterDistance 越界抛异常。
        Load += (_, _) =>
        {
            var area = Screen.FromControl(this).WorkingArea;
            MinimumSize = new Size(Math.Min(1180, area.Width), Math.Min(720, area.Height));
            Width = Math.Min(Width, area.Width);
            Height = Math.Min(Height, area.Height);
            StartPosition = FormStartPosition.Manual;
            Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
            split.Panel1MinSize = 480;
            split.Panel2MinSize = 380;
            var distance = (int)(split.Width * 0.52);
            split.SplitterDistance = Math.Clamp(distance, split.Panel1MinSize, Math.Max(split.Panel1MinSize, split.Width - split.Panel2MinSize));
        };

        ConfigureGrid(_candidates, true);
        _candidates.MultiSelect = true;
        _candidates.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "选择", Width = 46, MinimumWidth = 46 });
        _candidates.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "软件", DataPropertyName = "Name", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 170, MinimumWidth = 120 });
        _candidates.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "分类", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 110 });
        _candidates.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "判定", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 140, MinimumWidth = 110 });
        _candidates.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "目录", DataPropertyName = "Path", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 260, MinimumWidth = 160 });
        foreach (DataGridViewColumn column in _candidates.Columns) column.ReadOnly = column.Index != 0;
        _candidates.CurrentCellDirtyStateChanged += (_, _) => { if (_candidates.IsCurrentCellDirty) _candidates.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        _candidates.ShowCellToolTips = true;
        _candidates.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || _candidates.Rows[e.RowIndex].Tag is not SoftwareProfile profile) return;
            var copies = CopyPaths(profile);
            e.ToolTipText = $"{profile.DisplayName}\r\n{profile.InstallRoot}" + (copies.Count > 0 ? "\r\n同产品其他副本：\r\n" + string.Join("\r\n", copies) : "");
        };
        _candidates.SelectionChanged += (_, _) => { ShowSelectedCandidateEvidence(); SyncCurrentBatchPlan(); };

        ConfigureGrid(_residuals, true);
        _residuals.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "选择", Width = 46, MinimumWidth = 46 });
        _residuals.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "阶段", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 70 });
        _residuals.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "类型", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 90, MinimumWidth = 80 });
        _residuals.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "风险", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 70 });
        _residuals.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "目标", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 260, MinimumWidth = 150 });
        _residuals.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "状态", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 90 });
        _residuals.ShowCellToolTips = true;
        _residuals.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex >= 0 && _residuals.Rows[e.RowIndex].Tag is ResidualItem item) e.ToolTipText = item.Target;
        };
        _residuals.SelectionChanged += (_, _) => ShowSelectedResidualEvidence();
        _residuals.CurrentCellDirtyStateChanged += (_, _) => { if (_residuals.IsCurrentCellDirty) _residuals.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        foreach (DataGridViewColumn column in _residuals.Columns) column.ReadOnly = column.Index != 0;

        _residualHint.Dock = DockStyle.Fill;
        _residualHint.TextAlign = ContentAlignment.MiddleCenter;
        _residualHint.ForeColor = SystemColors.GrayText;
        _residualHint.BackColor = SystemColors.Window;
        _residualHint.Text = "尚未生成清理计划。\r\n选择左侧候选后点击“生成清理计划”。";
        _residuals.Controls.Add(_residualHint);
    }

    private static Panel MakeGridPanel(DataGridView grid, string headerText)
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(0) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(MakeHeader(headerText), 0, 0);
        layout.Controls.Add(grid, 0, 1);
        return layout;
    }

    private static Label MakeHeader(string text) => new()
    {
        Text = text,
        Dock = DockStyle.Top,
        AutoSize = true,
        TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(8, 6, 8, 6),
        BorderStyle = BorderStyle.FixedSingle,
        BackColor = SystemColors.ControlLight
    };
    private Button MakeButton(string text, EventHandler handler)
    {
        var button = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(96, 32), Padding = new Padding(8, 3, 8, 3), Margin = new Padding(4) };
        button.Click += handler;
        _actionButtons.Add(button);
        return button;
    }
    private static void ConfigureGrid(DataGridView grid, bool editable)
    {
        grid.Dock = DockStyle.Fill;
        grid.Margin = new Padding(0);
        grid.Padding = new Padding(0);
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.ReadOnly = !editable;
        grid.RowHeadersVisible = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.MultiSelect = false;
        grid.AutoGenerateColumns = false;
        grid.BackgroundColor = SystemColors.Window;
        grid.BorderStyle = BorderStyle.None;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(4, 2, 4, 2);
    }

    private async void Scan_Click(object? sender, EventArgs e)
    {
        await RunBusy("正在扫描快捷方式、常见目录和运行痕迹……", async () =>
        {
            var progress = new Progress<string>(message => _status.Text = message);
            var result = await Task.Run(() => new DiscoveryService().Discover(new ScanOptions(), progress));
            _scanResult = result;
            PopulateCandidates();
            var hidden = result.Profiles.Count(x => x.Category is CandidateCategory.RuntimeSdk or CandidateCategory.DriverPackage);
            _status.Text = $"扫描完成：{result.Profiles.Count(x => x.Strength == EvidenceStrength.High)} 个高置信度候选，{result.Profiles.Count(x => x.Strength == EvidenceStrength.Medium)} 个解压包（需确认）。未执行删除。\r\n" +
                $"另有 {hidden} 个运行时/驱动包（切换筛选查看）；低置信度 {result.LowConfidenceProfiles.Count} 项；安装域存疑 {result.InstalledDomainProfiles.Count} 项；已排除安装版 {result.SkippedInstalled.Count} 个。";
            if (result.Profiles.Count == 0) _details.Text = "未发现解压候选。可切换筛选器查看低置信度或安装域存疑目录，也可点击“选择软件目录”直接指定解压软件目录。\r\n" + string.Join("\r\n", result.Warnings);
        });
    }

    private void PopulateCandidates()
    {
        _candidates.Rows.Clear();
        if (_scanResult is null) return;
        var all = _scanResult.Profiles;
        var profiles = _candidateFilter.SelectedIndex switch
        {
            1 => all,
            2 => all.Where(x => x.Strength == EvidenceStrength.High).ToList(),
            3 => all.Concat(_scanResult.LowConfidenceProfiles).Where(x => x.Category == CandidateCategory.RuntimeSdk).ToList(),
            4 => all.Concat(_scanResult.LowConfidenceProfiles).Where(x => x.Category == CandidateCategory.DriverPackage).ToList(),
            5 => _scanResult.LowConfidenceProfiles,
            6 => _scanResult.InstalledDomainProfiles,
            _ => all.Where(x => x.Category is not (CandidateCategory.RuntimeSdk or CandidateCategory.DriverPackage)).ToList()
        };
        var keyword = _search.Text.Trim();
        if (keyword.Length > 0)
            profiles = profiles.Where(x => x.DisplayName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                x.InstallRoot.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                x.Publisher.Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToList();
        profiles = profiles.OrderBy(CategoryRank).ThenBy(x => x.GroupKey.Length > 0 ? x.GroupKey : x.DisplayName).ThenByDescending(x => x.Score).ToList();
        var copyCounts = all.Where(x => x.GroupKey.Length > 0).GroupBy(x => x.GroupKey, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var checkedRoots = _plansBatch.Select(p => p.Profile.InstallRoot).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in profiles)
        {
            var name = profile.DisplayName;
            if (profile.GroupKey.Length > 0 && copyCounts.TryGetValue(profile.GroupKey, out var copies)) name += $"（{copies} 副本）";
            var index = _candidates.Rows.Add(checkedRoots.Contains(profile.InstallRoot), name, DisplayText.Category(profile.Category), VerdictText(profile), profile.InstallRoot);
            var row = _candidates.Rows[index];
            row.Tag = profile;
            if (profile.Kind == InstallKind.InstalledDomainUnmatched) row.DefaultCellStyle.BackColor = Color.MistyRose;
            else if (profile.Category is CandidateCategory.RuntimeSdk or CandidateCategory.DriverPackage) row.DefaultCellStyle.BackColor = Color.Gainsboro;
            else if (profile.Strength != EvidenceStrength.High) row.DefaultCellStyle.BackColor = Color.LightYellow;
        }
    }

    private static int CategoryRank(SoftwareProfile profile) => profile.Category switch
    {
        CandidateCategory.PortableApp => 0,
        CandidateCategory.Game => 1,
        CandidateCategory.RuntimeSdk => 2,
        CandidateCategory.DriverPackage => 3,
        CandidateCategory.Component => 4,
        _ => 5
    };

    private static string VerdictText(SoftwareProfile profile)
    {
        var verdict = profile.Kind switch
        {
            InstallKind.Portable when profile.Strength == EvidenceStrength.High => "高置信度",
            InstallKind.Portable => "解压包·需确认",
            InstallKind.InstalledDomainUnmatched => "安装域存疑",
            _ => "低置信度"
        };
        return profile.NameAmbiguous ? verdict + "·名称歧义" : verdict;
    }

    private List<string> CopyPaths(SoftwareProfile profile)
    {
        if (_scanResult is null || profile.GroupKey.Length == 0) return [];
        return _scanResult.Profiles.Where(x => x != profile && x.GroupKey.Equals(profile.GroupKey, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.InstallRoot).ToList();
    }

    private void Browse_Click(object? sender, EventArgs e)
    {
        using var dialog = new FolderBrowserDialog { Description = "选择解压软件的主目录（不是单个 exe）", ShowNewFolderButton = false };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var profile = new ProfileBuilder().BuildFromRoot(dialog.SelectedPath, null, EvidenceSource.Manual);
            var detector = new InstalledDetector();
            var entries = detector.LoadInstalledEntries();
            var installed = detector.FindInstalledEntry(profile, entries);
            if (installed is not null) throw new InvalidOperationException($"检测到安装版卸载项“{installed}”，请使用系统卸载器");
            var domain = detector.GetInstallDomain(profile.InstallRoot, entries);
            if (domain.Length > 0) throw new InvalidOperationException($"目录位于安装域“{domain}”且未匹配卸载项，为避免误删已阻止添加");
            CandidateClassifier.Classify(profile);
            var index = _candidates.Rows.Add(false, profile.DisplayName, DisplayText.Category(profile.Category), VerdictText(profile), profile.InstallRoot);
            _candidates.Rows[index].Tag = profile;
            _candidates.ClearSelection();
            _candidates.Rows[index].Selected = true;
            _status.Text = "已添加手动指定的软件目录。";
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "无法添加", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private async void Plan_Click(object? sender, EventArgs e)
    {
        var profiles = SelectedProfiles();
        if (profiles.Count == 0) { MessageBox.Show(this, "请先扫描并选择一个或多个候选，或手动选择软件目录。"); return; }
        var blocked = profiles.Where(p => p.Kind == InstallKind.InstalledDomainUnmatched).ToList();
        if (blocked.Count > 0)
        {
            MessageBox.Show(this, $"安装域存疑目录不能生成清理计划：{string.Join("、", blocked.Select(x => x.DisplayName))}。请使用系统卸载器，或确认它是独立解压软件后从其非安装域目录添加。", "已阻止", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        await RunBusy("正在生成证据链清理计划……", async () =>
        {
            var progress = new Progress<string>(message => _status.Text = message);
            _plansBatch.Clear();
            foreach (var profile in profiles)
            {
                var plan = await Task.Run(() => _plans.CreatePlan(profile, new ScanOptions { IncludeDirectoryScan = false }, progress));
                _plansBatch.Add(plan);
            }
            _plan = _plansBatch.First();
            ShowPlan(_plan);
            if (_plan.Warnings.Count > 0) _details.Text = "提示（仅展示，不会删除）：\r\n" + string.Join("\r\n", _plan.Warnings);
            if (_plansBatch.Count == 1)
                _status.Text = $"计划已保存：{_plans.GetPlanPath(_plan)}；尚未删除任何内容。";
            else
                _status.Text = $"已为 {_plansBatch.Count} 个软件分别生成独立计划（备份目录互不混合）：{string.Join("、", _plansBatch.Select(p => p.Profile.DisplayName))}。点击候选可切换查看各自残留清单。";
        });
    }

    private async void Execute_Click(object? sender, EventArgs e)
    {
        if (_plan is null) { MessageBox.Show(this, "请先生成清理计划。"); return; }
        SyncSelections();

        if (_plansBatch.Count > 1)
        {
            var batch = _plansBatch;
            var lines = string.Join("\r\n", batch.Select(p => $"· {p.Profile.DisplayName} —— {Path.GetFileName(p.BackupDirectory)}"));
            var confirmMessage = $"将分别备份并清理 {batch.Count} 个软件；每个软件的计划和备份目录相互独立，可单独回滚。\r\n{lines}\r\n\r\n当前勾选的残留项按当前计划执行；其余计划使用默认勾选。请逐项核对后确认。";
            if (MessageBox.Show(this, confirmMessage, "确认批量备份并清理", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            var results = new List<(string Name, UninstallPlan Plan)>();
            await RunBusy("正在批量备份并清理……", async () =>
            {
                var progress = new Progress<string>(progressMessage => _status.Text = progressMessage);
                foreach (var plan in batch)
                {
                    _plans.SavePlan(plan);
                    try
                    {
                        var result = await Task.Run(() => new OperationExecutor(_plans).Execute(plan, _stopProcesses.Checked, progress));
                        results.Add((result.Profile.DisplayName, result));
                    }
                    catch (Exception ex)
                    {
                        plan.Warnings.Add("批量执行中断：" + ex.Message);
                        results.Add((plan.Profile.DisplayName, plan));
                    }
                }
            });
            _plan = results[^1].Plan;
            ShowPlan(_plan);
            var summary = results.Select(r =>
            {
                var deleted = r.Plan.Items.Count(x => x.Status == ExecutionStatus.Deleted);
                var failed = r.Plan.Items.Count(x => x.Status == ExecutionStatus.Failed);
                var pending = r.Plan.Items.Count(x => x.Status == ExecutionStatus.PendingReboot);
                var text = $"{r.Name}：{deleted} 项已清理";
                if (pending > 0) text += $"，{pending} 项待重启";
                if (failed > 0) text += $"，{failed} 项失败";
                return text;
            });
            _details.Text = "批量结果：\r\n" + string.Join("\r\n", summary);
            _status.Text = $"批量完成：{results.Count} 个计划；每项的备份与报告分别位于各自操作目录。";
            return;
        }

        var selected = _plan.Items.Where(x => x.Selected && x.Verdict != ProtectionVerdict.Deny).ToList();
        if (selected.Count == 0) { MessageBox.Show(this, "没有已勾选且允许清理的项目。"); return; }
        var message = $"将先备份，再按两阶段清理 {selected.Count} 个项目：先卸载软件主目录，再清理残留文件夹与注册表。\r\n软件：{_plan.Profile.DisplayName}\r\n操作 ID：{_plan.OperationId}\r\n备份目录：{_plan.BackupDirectory}\r\n\r\n默认高置信度项已勾选；防火墙规则与最近使用记录需手动勾选。\r\n若软件仍在运行且未勾选结束进程，将自动阻止清理主目录。请确认你已逐项核对目标路径。";
        if (MessageBox.Show(this, message, "确认备份并清理", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        await RunBusy("正在备份并清理……", async () =>
        {
            _plans.SavePlan(_plan);
            var result = await Task.Run(() => new OperationExecutor(_plans).Execute(_plan, _stopProcesses.Checked, new Progress<string>(message => _status.Text = message)));
            ShowPlan(result);
            var failed = result.Items.Count(x => x.Status == ExecutionStatus.Failed);
            var pending = result.Items.Count(x => x.Status == ExecutionStatus.PendingReboot);
            _status.Text = $"执行完成：{result.Items.Count(x => x.Status == ExecutionStatus.Deleted)} 项已清理，{failed} 项失败" +
                (pending > 0 ? $"，{pending} 项将在重启后删除（回滚可取消登记）" : "") + $"。报告：{_plans.GetPlanPath(result)}";
        });
    }

    private async void Rollback_Click(object? sender, EventArgs e)
    {
        using var dialog = new HistoryDialog(_plans);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.SelectedPlan is null) return;
        var plan = dialog.SelectedPlan;
        try
        {
            if (MessageBox.Show(this, $"将从备份还原操作：\r\n{plan.OperationId}\r\n{plan.Profile.DisplayName}", "确认回滚", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await RunBusy("正在回滚……", async () =>
            {
                var result = await Task.Run(() => new OperationExecutor(_plans).Rollback(plan, new Progress<string>(message => _status.Text = message)));
                var conflicts = result.Items.Where(x => x.ConflictDetected).ToList();
                if (conflicts.Count > 0)
                {
                    var names = string.Join("\r\n", conflicts.Select(x => "· " + x.Target));
                    var choice = MessageBox.Show(this, $"有 {conflicts.Count} 项检测到被其他程序改动，已按安全策略跳过、未覆盖：\r\n{names}\r\n\r\n是否强制按删除前快照还原这些项？", "回滚存在冲突", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                    if (choice == DialogResult.Yes)
                    {
                        result = await Task.Run(() => new OperationExecutor(_plans).Rollback(result, new Progress<string>(message => _status.Text = message), forceConflicts: true));
                    }
                }
                SyncBatchPlan(result);
                _plan = result;
                ShowPlan(result);
                _status.Text = "回滚流程已结束，请逐项检查状态。";
                MessageBox.Show(this, $"已完成回滚：{result.Profile.DisplayName}", "回滚完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "回滚失败", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private void ExportReport_Click(object? sender, EventArgs e)
    {
        if (_plan is null) { MessageBox.Show(this, "请先生成清理计划。"); return; }
        using var dialog = new SaveFileDialog
        {
            Title = "导出 Markdown 报告",
            Filter = "Markdown|*.md",
            FileName = $"{_plan.OperationId}-报告.md"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        File.WriteAllText(dialog.FileName, PlanReport.ToMarkdown(_plan), System.Text.Encoding.UTF8);
        _status.Text = $"报告已导出：{dialog.FileName}";
    }

    private void OpenData_Click(object? sender, EventArgs e)
    {
        var operations = Path.Combine(_plans.DataRoot, "operations");
        Directory.CreateDirectory(operations);
        Process.Start(new ProcessStartInfo("explorer.exe", operations) { UseShellExecute = true });
    }

    private void Help_Click(object? sender, EventArgs e)
    {
        using var dialog = new HelpDialog();
        dialog.ShowDialog(this);
    }

    private async void Update_Click(object? sender, EventArgs e)
    {
        await RunBusy("正在检查更新……", async () =>
        {
            var info = await Task.Run(() => UpdateChecker.CheckAsync());
            if (info is null)
            {
                MessageBox.Show(this, "未配置更新渠道，或当前处于离线状态；暂未检查到新版本。", "检查更新", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!info.IsNewer)
            {
                MessageBox.Show(this, $"当前已是最新版本：{UpdateChecker.CurrentVersion}", "检查更新", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var note = string.IsNullOrWhiteSpace(info.Note) ? "" : $"\r\n说明：{info.Note}";
            MessageBox.Show(this, $"发现新版本：{info.LatestVersion}{note}\r\n下载地址：{info.DownloadUrl}\r\n（工具不会自动下载或安装）", "检查更新", MessageBoxButtons.OK, MessageBoxIcon.Information);
        });
    }

    private SoftwareProfile? SelectedProfile() => _candidates.SelectedRows.Count > 0 ? _candidates.SelectedRows[0].Tag as SoftwareProfile : null;

    private List<SoftwareProfile> SelectedProfiles()
    {
        var list = new List<SoftwareProfile>();
        foreach (DataGridViewRow row in _candidates.Rows)
            if (row.Tag is SoftwareProfile profile && Convert.ToBoolean(row.Cells[0].Value ?? false)) list.Add(profile);
        return list;
    }

    // 回滚/执行后把最新计划对象同步回批次列表，避免切换候选时仍显示旧对象上的“已清理”状态。
    private void SyncBatchPlan(UninstallPlan result)
    {
        var index = _plansBatch.FindIndex(p =>
            p.OperationId.Equals(result.OperationId, StringComparison.OrdinalIgnoreCase) ||
            p.BackupDirectory.Equals(result.BackupDirectory, StringComparison.OrdinalIgnoreCase) ||
            p.Profile.InstallRoot.Equals(result.Profile.InstallRoot, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;
        var old = _plansBatch[index];
        // 按目标路径保留用户在旧计划上的勾选状态，避免对象替换后勾选被重置。
        foreach (var fresh in result.Items)
        {
            var prev = old.Items.FirstOrDefault(x => x.Target.Equals(fresh.Target, StringComparison.OrdinalIgnoreCase));
            if (prev is not null) fresh.Selected = prev.Selected;
        }
        _plansBatch[index] = result;
    }

    private void SyncCurrentBatchPlan()
    {
        var profile = SelectedProfile();
        if (profile is null || _plansBatch.Count == 0) return;
        var match = _plansBatch.FirstOrDefault(p => p.Profile.InstallRoot.Equals(profile.InstallRoot, StringComparison.OrdinalIgnoreCase));
        if (match is null) return;
        SyncSelections();
        _plan = match;
        ShowPlan(match);
    }
    private void ShowSelectedCandidateEvidence()
    {
        if (SelectedProfile() is not { } profile) return;
        var version = DisplayText.Version(profile.Version);
        var copies = CopyPaths(profile);
        var lines = new List<string>
        {
            profile.DisplayName,
            $"分类：{DisplayText.Category(profile.Category)}    证据强度：{DisplayText.Strength(profile.Strength)}",
            $"主程序：{profile.PrimaryExe}",
            $"发布者：{profile.Publisher}    版本：{(version.Length > 0 ? version : "未识别")}",
            $"包根特征：{string.Join("、", profile.PackageMarkers)}",
            $"安装域：{profile.InstallDomain}    匹配卸载项：{(profile.MatchedInstallEntry.Length > 0 ? profile.MatchedInstallEntry : "无")}"
        };
        if (profile.NameAmbiguous) lines.Add("提示：目录名不明确，请核对主程序和存档内容后再处理。");
        if (copies.Count > 0)
        {
            lines.Add($"同产品其他副本（{copies.Count} 个，清理计划一次只处理当前选中的一个）：");
            lines.AddRange(copies.Select(x => "  · " + x));
        }
        lines.Add($"已归并组件目录：{profile.ChildDirectories.Count} 个；组件程序：{profile.ChildExecutables.Count} 个");
        lines.AddRange(profile.ChildDirectories.Take(15).Select(x => "  └ " + x));
        if (profile.ChildDirectories.Count > 15) lines.Add($"  └ ……其余 {profile.ChildDirectories.Count - 15} 个见扫描报告");
        lines.Add("证据：");
        lines.AddRange(profile.Evidence.Select(x => $"- [{DisplayText.Source(x.Source)}] +{x.Weight}：{x.Detail}"));
        _details.Text = string.Join("\r\n", lines);
    }
    private void ShowSelectedResidualEvidence()
    {
        if (_residuals.SelectedRows.Count == 0 || _residuals.SelectedRows[0].Tag is not ResidualItem item) return;
        _details.Text = $"{item.Target}\r\n类型：{DisplayText.ResidualKind(item.Kind)}    风险：{DisplayText.Risk(item.Risk)}    保护判定：{DisplayText.Verdict(item.Verdict)}\r\n证据：{item.Evidence}\r\n{item.Reason}\r\n{item.Error}";
    }
    private void ShowPlan(UninstallPlan plan)
    {
        _residuals.Rows.Clear();
        foreach (var item in plan.Items)
        {
            var index = _residuals.Rows.Add(item.Selected, item.Stage == 1 ? "卸载" : "残留", DisplayText.ResidualKind(item.Kind), DisplayText.Risk(item.Risk), item.Target, DisplayText.Status(item.Status));
            var row = _residuals.Rows[index];
            row.Tag = item;
            if (item.Verdict == ProtectionVerdict.Deny)
            {
                row.Cells[0].ReadOnly = true;
                row.DefaultCellStyle.BackColor = Color.MistyRose;
            }
            else if (item.Verdict == ProtectionVerdict.RequireConfirmation) row.DefaultCellStyle.BackColor = Color.LightYellow;
        }
        _residualHint.Visible = plan.Items.Count == 0;
    }
    private void SyncSelections()
    {
        if (_plan is null) return;
        foreach (DataGridViewRow row in _residuals.Rows)
            if (row.Tag is ResidualItem item && item.Verdict != ProtectionVerdict.Deny) item.Selected = Convert.ToBoolean(row.Cells[0].Value ?? false);
    }
    private async Task RunBusy(string message, Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        // 忙期只禁用操作按钮，不再把整个窗体光标设为沙漏，避免鼠标在窗口内始终显示等待光标。
        foreach (var button in _actionButtons) button.Enabled = false;
        _status.Text = message;
        try { await action(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "操作失败", MessageBoxButtons.OK, MessageBoxIcon.Error); _status.Text = "失败：" + ex.Message; }
        finally
        {
            _busy = false;
            foreach (var button in _actionButtons) button.Enabled = true;
        }
    }
}
