using System.Text;
using Uninstaller.Core;

namespace Uninstaller.Engine;

// 计划预览报告：把画像、两阶段清单、证据、判定、备份路径与校验结果导出为 Markdown，供执行前人工审阅留档。
public static class PlanReport
{
    public static string ToMarkdown(UninstallPlan plan)
    {
        var sb = new StringBuilder();
        var profile = plan.Profile;
        var state = !plan.IsApplied ? "待执行" : plan.RolledBackAt.HasValue ? "已回滚" : "已执行";

        sb.Append("# ").AppendLine(Escape(profile.DisplayName));
        sb.AppendLine();
        sb.AppendLine($"> 操作 ID：`{plan.OperationId}`　备份目录：`{plan.BackupDirectory}`");
        sb.AppendLine($"> 创建时间：{plan.CreatedAt:yyyy-MM-dd HH:mm:ss}　状态：{state}");
        sb.AppendLine();

        sb.AppendLine("## 软件画像");
        sb.AppendLine($"- 主程序：{Escape(profile.PrimaryExe)}");
        sb.AppendLine($"- 发布者：{Escape(profile.Publisher)}　版本：{(string.IsNullOrWhiteSpace(profile.Version) ? "未识别" : Escape(profile.Version))}");
        sb.AppendLine($"- 分类：{DisplayText.Category(profile.Category)}　证据强度：{DisplayText.Strength(profile.Strength)}");
        sb.AppendLine($"- 安装域：{(string.IsNullOrWhiteSpace(profile.InstallDomain) ? "无" : Escape(profile.InstallDomain))}　匹配卸载项：{(string.IsNullOrWhiteSpace(profile.MatchedInstallEntry) ? "无" : Escape(profile.MatchedInstallEntry))}");
        if (profile.PackageMarkers.Count > 0)
            sb.AppendLine($"- 包根特征：{string.Join("、", profile.PackageMarkers.Select(Escape))}");
        sb.AppendLine();

        sb.AppendLine($"## 清理清单（{plan.Items.Count} 项）");
        sb.AppendLine();
        sb.AppendLine("| 勾选 | 阶段 | 类型 | 风险 | 判定 | 状态 | 备份校验 | 目标 |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var item in plan.Items)
        {
            sb.AppendLine(string.Join(" | ",
                item.Selected ? "√" : "—",
                item.Stage == 1 ? "卸载" : "残留",
                DisplayText.ResidualKind(item.Kind),
                DisplayText.Risk(item.Risk),
                DisplayText.Verdict(item.Verdict),
                DisplayText.Status(item.Status),
                item.BackupVerified ? "是" : "否",
                Escape(item.Target)));
        }
        sb.AppendLine();

        sb.AppendLine("### 依据与判定");
        foreach (var item in plan.Items)
        {
            sb.AppendLine($"- [{DisplayText.ResidualKind(item.Kind)}] {Escape(item.Target)}");
            sb.AppendLine($"  - 依据：{Escape(item.Evidence)}");
            sb.AppendLine($"  - 判定：{Escape(item.Reason)}");
            if (!string.IsNullOrWhiteSpace(item.Error)) sb.AppendLine($"  - 错误：{Escape(item.Error)}");
            if (item.RebootPendingPaths.Count > 0) sb.AppendLine($"  - 待重启删除路径：{string.Join("、", item.RebootPendingPaths.Select(Escape))}");
        }
        sb.AppendLine();

        if (plan.Warnings.Count > 0)
        {
            sb.AppendLine("## 提示（仅展示，不会删除）");
            foreach (var warning in plan.Warnings) sb.AppendLine($"- {Escape(warning)}");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string Escape(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "" : text.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}
