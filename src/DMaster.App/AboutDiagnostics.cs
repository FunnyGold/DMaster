using System.IO;
using System.Runtime.InteropServices;
using DMaster.Core;

namespace DMaster.App;

/// <summary>
/// 「关于 → 数据与诊断」里的只读摘要 / 复制文本生成器。
/// 只汇总版本、运行环境、程序路径与任务计数；绝不读取或输出任务地址、任务名、Cookie、
/// 密码、代理凭据或设置值，也不访问网络。新增字段前请先确认不会带出任何私密信息。
/// </summary>
public static class AboutDiagnostics
{
    /// <summary>当前运行形态：安装版 / 便携版（判定沿用更新服务）。</summary>
    public static string Edition => UpdateService.IsInstalledCopy() ? "安装版" : "便携版";

    /// <summary>运行形态的英文标记，方便问题反馈时辨认。</summary>
    public static string EditionCode => UpdateService.IsInstalledCopy() ? "Installed" : "Portable";

    public static string ThemeDisplay =>
        string.Equals(ThemeManager.Current, ThemeManager.Dark, StringComparison.OrdinalIgnoreCase) ? "深色" : "浅色";

    /// <summary>生成诊断摘要。界面只读文本框与「复制诊断信息」共用这一份内容。</summary>
    public static string Build()
    {
        var total = 0;
        var running = 0;
        var queued = 0;

        // 未初始化（例如单独调用本方法做自检）时只输出 0，不触碰任何设置。
        var manager = AppServices.Initialized ? AppServices.Manager : null;
        if (manager is not null)
        {
            foreach (var task in manager.Tasks)
            {
                total++;
                switch (task.State)
                {
                    case TaskState.Probing:
                    case TaskState.Downloading:
                        running++;
                        break;
                    case TaskState.Queued:
                    case TaskState.Held:
                        queued++;
                        break;
                }
            }
        }

        var exeDir = "";
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe)) exeDir = Path.GetDirectoryName(exe) ?? "";
        }
        catch
        {
            // 取不到进程路径时留空即可，不影响其它诊断字段。
        }

        var nl = Environment.NewLine;
        var sb = new System.Text.StringBuilder();
        sb.Append("DMaster 诊断信息").Append(nl);
        sb.Append("生成时间: ").Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz")).Append(nl);
        sb.Append(nl);
        sb.Append("[版本]").Append(nl);
        sb.Append("Version: ").Append(AppInfo.Version).Append(nl);
        sb.Append("Commit: ").Append(AppInfo.CommitDisplay).Append(nl);
        sb.Append("InformationalVersion: ").Append(AppInfo.InformationalVersion).Append(nl);
        sb.Append("InstalledOrPortable: ").Append(Edition).Append(" (").Append(EditionCode).Append(')').Append(nl);
        sb.Append("Theme: ").Append(ThemeManager.Current).Append("（").Append(ThemeDisplay).Append("）").Append(nl);
        sb.Append(nl);
        sb.Append("[运行环境]").Append(nl);
        sb.Append("Windows: ").Append(RuntimeInformation.OSDescription).Append(nl);
        sb.Append("ProcessArchitecture: ").Append(RuntimeInformation.ProcessArchitecture).Append(nl);
        sb.Append("OSArchitecture: ").Append(RuntimeInformation.OSArchitecture).Append(nl);
        sb.Append(".NET Runtime: ").Append(RuntimeInformation.FrameworkDescription).Append(nl);
        sb.Append(nl);
        sb.Append("[路径]").Append(nl);
        sb.Append("DataDir: ").Append(DataPaths.Dir).Append(nl);
        sb.Append("ExeDir: ").Append(exeDir).Append(nl);
        sb.Append("BaseDir: ").Append(AppContext.BaseDirectory).Append(nl);
        sb.Append(nl);
        sb.Append("[任务]").Append(nl);
        sb.Append("TaskTotal: ").Append(total).Append(nl);
        sb.Append("TaskRunning: ").Append(running).Append(nl);
        sb.Append("TaskQueued: ").Append(queued);
        return sb.ToString();
    }
}
