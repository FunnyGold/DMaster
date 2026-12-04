using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace DMaster.App;

/// <summary>
/// ED2K 链接的"接力"：DMaster 不做 ED2K 引擎，只负责认出来并交给系统里注册的客户端。
/// </summary>
internal static class Ed2kLink
{
    public const string Prefix = "ed2k://";

    public static bool IsLink(string? text)
        => !string.IsNullOrWhiteSpace(text) && text.TrimStart().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 统一的提示 + 转交。用户没设过默认程序时会弹选择窗；
    /// 设过就直接用配置的程序（"shell" 表示系统关联）。
    /// </summary>
    public static bool HandOff(string link, string reason)
    {
        var settings = AppServices.Settings;

        // 设置里关掉 ED2K 后，什么都不做、也不启动任何程序
        if (settings is { Ed2kEnabled: false }) return false;
        var configured = settings?.Ed2kHandler ?? "";

        if (!string.IsNullOrEmpty(configured))
        {
            if (Run(configured, link, out var error, out var firstRun))
            {
                if (firstRun) NoticeFirstRun();
                return true;
            }

            AppServices.ShowError(
                $"用配置的方式打开 ED2K 链接失败：{error}\n\n" +
                "可以到「设置 → BitTorrent → ED2K 链接用哪个程序打开」换一个。");
            return false;
        }

        if (Ed2kClients.Discover().Count == 0 && Ed2kClients.ShellHandlerName() == null)
        {
            AppServices.ShowError(
                reason + "\n\n系统里没有检测到任何支持 ED2K 的程序。\n" +
                "装一个 eMule、BitComet 电驴插件或迅雷之后，再来点这个链接。");
            return false;
        }

        var dlg = new Ed2kChooserWindow(link, reason) { Owner = System.Windows.Application.Current?.MainWindow };
        if (dlg.ShowDialog() != true || string.IsNullOrEmpty(dlg.SelectedValue)) return false;

        if (!Run(dlg.SelectedValue!, link, out var launchError, out var first))
        {
            AppServices.ShowError("打开 ED2K 链接失败：" + launchError);
            return false;
        }

        if (first) NoticeFirstRun();

        if (dlg.Remember && settings != null)
        {
            settings.Ed2kHandler = dlg.SelectedValue!;
            AppServices.SaveSettings();
        }

        return true;
    }
    private const string Bundled = "bundled";

    /// <summary>按选择执行：内置 eMule 走 Ed2kRunner，其它交给外部程序。</summary>
    private static bool Run(string value, string link, out string? error, out bool firstRun)
    {
        firstRun = false;

        if (string.Equals(value, Bundled, StringComparison.OrdinalIgnoreCase))
            return Ed2kRunner.Submit(link, out error, out firstRun);

        return Ed2kClients.Launch(value, link, out error);
    }

    private static void NoticeFirstRun()
    {
        NotificationHost.Show(
            "ED2K 首次使用",
            "请在打开的 eMule 窗口里完成初始化向导（一路「下一页」→「完成」）。",
            "完成后 eMule 会留在后台运行，以后只会在后台下载。");
    }

    /// <summary>从一条 ed2k 链接里取出文件名，用来做提示文案。</summary>
    public static string Describe(string link)
    {
        try
        {
            var parts = link.Split('|');
            // ed2k://|file|名字|大小|hash|/
            if (parts.Length >= 4 && string.Equals(parts[1], "file", StringComparison.OrdinalIgnoreCase))
            {
                // ed2k 链接里的文件名常是 URL 编码的（UTF-8），显示前解码
                var name = parts[2];
                try { name = Uri.UnescapeDataString(name); } catch { }
                if (long.TryParse(parts[3], out var size))
                    return $"{name}（{Core.DownloadTask.FormatBytes(size)}）";
                return name;
            }

            if (parts.Length >= 4 && string.Equals(parts[1], "server", StringComparison.OrdinalIgnoreCase))
                return $"服务器 {parts[2]}:{parts[3]}";
        }
        catch
        {
            // 解析不了就只给个前缀
        }

        return link.Length > 80 ? link[..80] + "…" : link;
    }
}
