using System.Text;

namespace Uninstaller.Ui;

// 使用说明弹窗：集中展示操作步骤、安全边界与注意事项，只读文本，可滚动。
public sealed class HelpDialog : Form
{
    public HelpDialog()
    {
        Text = "使用说明与注意事项";
        Width = 720;
        Height = 620;
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(560, 420);
        Font = new Font("Microsoft YaHei UI", 9F);

        var box = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Window,
            BorderStyle = BorderStyle.None,
            Font = new Font("Microsoft YaHei UI", 9F),
            Text = BuildText()
        };
        Controls.Add(box);

        var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8, 8, 8, 8) };
        var closeButton = new Button { Text = "关闭", AutoSize = true, Margin = new Padding(4, 0, 4, 0), DialogResult = DialogResult.Cancel };
        closeButton.Click += (_, _) => Close();
        panel.Controls.Add(closeButton);
        Controls.Add(panel);
    }

    private static string BuildText()
    {
        var builder = new StringBuilder();
        builder.AppendLine("一、工具用途");
        builder.AppendLine("用于发现“解压即用”的绿色/便携软件，按证据链列出文件、目录、注册表、防火墙规则、最近使用记录、服务、计划任务和环境变量残留；人工勾选确认后先备份再清理，并可回滚。本工具不接管正规安装版软件，请使用系统卸载器。");
        builder.AppendLine();
        builder.AppendLine("二、操作步骤");
        builder.AppendLine("1. 点击“扫描候选”，或点击“选择软件目录”直接指定绿色软件主目录。");
        builder.AppendLine("2. 核对候选的主程序、发布者、版本和证据来源；在候选左侧勾选小方框纳入批量处理，单击行仅查看证据。");
        builder.AppendLine("3. 点击“生成清理计划”。此步只扫描，不删除。多选时为每个软件分别生成独立计划和独立备份目录。");
        builder.AppendLine("4. 逐项检查目标路径、命中证据和保护判定，再决定是否勾选。默认只勾选高置信度且允许清理的项目。");
        builder.AppendLine("5. 点击“备份并清理勾选项”。先完成全部备份并校验，再按两阶段执行：先卸载软件主目录，后清理残留。");
        builder.AppendLine("6. 如需还原，点击“回滚历史操作”，在历史面板选择对应计划；回滚完成会弹出提示。");
        builder.AppendLine("7. 点击“导出报告”可把当前计划的画像、清单、证据与判定导出为 Markdown；“打开备份目录”直达 operations 目录。");
        builder.AppendLine();
        builder.AppendLine("三、安全边界（请务必阅读）");
        builder.AppendLine("· 默认只扫描；删除前必须人工勾选；先备份并校验完整性；全程可回滚。");
        builder.AppendLine("· 注册表只删值数据包含完整软件路径的具体值，不按产品名模糊整键清除。");
        builder.AppendLine("· 防火墙规则只删引用该软件的具体规则值；最近使用记录需手动勾选；跳转列表与预读取仅展示不删除。");
        builder.AppendLine("· 软件仍在运行且未勾选结束进程时，自动阻止清理主目录并列出占用进程。");
        builder.AppendLine("· 系统目录、共享组件、用户存档、安装域存疑目录受保护，不放宽。");
        builder.AppendLine("· 注册表/服务回滚按删除前快照还原；若清理后同一位置又被其他程序改动，回滚前会检测冲突并提示，不会静默覆盖。");
        builder.AppendLine();
        builder.AppendLine("四、注意事项");
        builder.AppendLine("· 清理 HKLM、系统环境变量、服务或部分计划任务时，请右键“以管理员身份运行”。");
        builder.AppendLine("· 未签名的 exe 首次启动可能触发 SmartScreen：点击“更多信息”→“仍要运行”。");
        builder.AppendLine("· 备份与回收站在需要回滚前请勿清理；缓存文件可随时删除，由下次扫描重建。");
        builder.AppendLine("· 本工具不能保证“绝不会误删”，正式清理前请先小范围验证并逐项核对目标路径。");
        return builder.ToString();
    }
}
