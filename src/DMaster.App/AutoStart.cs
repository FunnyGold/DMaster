using System.IO;
using Microsoft.Win32;

namespace DMaster.App;

/// <summary>
/// 开机自启。优先写 HKCU 的 Run 键（干净、不产生文件）；
/// 如果被系统策略或安全软件挡住，就退回「启动」文件夹里的快捷方式。
/// 两种方式都不需要管理员权限。
/// </summary>
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DMaster";

    /// <summary>
    /// 开机自启时带上这个参数，程序启动后直接进托盘。
    /// 手动双击 exe 没有这个参数，所以仍然是正常打开主窗口。
    /// </summary>
    public const string TrayArg = "--tray";

    private static string ExePath =>
        Environment.ProcessPath
        ?? Path.Combine(AppContext.BaseDirectory, "DMaster.exe");

    private static string ShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "DMaster.lnk");

    /// <summary>当前的启动项是否指向这个 exe。</summary>
    public static bool IsEnabled => HasRunValue || File.Exists(ShortcutPath);

    private static bool HasRunValue
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                var value = key?.GetValue(ValueName) as string;
                if (string.IsNullOrWhiteSpace(value)) return false;

                // 现在写进去的形如 "C:\...\DMaster.exe" --tray，老版本没有后面那段。
                // 两边都要认，否则勾了自启却显示没勾上。
                return string.Equals(ExeFromCommand(value), ExePath, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>从注册表命令串里取出 exe 路径（带引号的形式和带参数的形式都要认）。</summary>
    private static string ExeFromCommand(string command)
    {
        var text = command.Trim();

        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : text.Trim('"');
        }

        var space = text.IndexOf(' ');
        return space > 0 ? text[..space] : text;
    }

    /// <summary>开启或关闭自启，返回是否成功。</summary>
    public static bool Apply(bool enabled, bool startMinimized = false)
    {
        if (!enabled)
        {
            var removedRun = RemoveRunValue();
            var removedLink = RemoveShortcut();
            return removedRun && removedLink;
        }

        // 优先注册表；被拒时退回启动文件夹
        return WriteRunValue(startMinimized) || WriteShortcut(startMinimized);
    }

    private static bool WriteRunValue(bool startMinimized)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (key is null) return false;

            var command = $"\"{ExePath}\"" + (startMinimized ? " " + TrayArg : "");
            key.SetValue(ValueName, command);
            return true;
        }
        catch (Exception ex)
        {
            Diag.Log("autostart: registry write denied, falling back to startup folder: " + ex.GetType().Name);
            return false;
        }
    }

    private static bool RemoveRunValue()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex)
        {
            // 删不掉通常意味着本来就没有（或被策略挡住），不打断用户
            Diag.Log("autostart: registry delete skipped: " + ex.GetType().Name);
            return true;
        }
    }

    private static bool WriteShortcut(bool startMinimized)
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type is null) return false;

            dynamic shell = Activator.CreateInstance(type)!;
            dynamic shortcut = shell.CreateShortcut(ShortcutPath);

            shortcut.TargetPath = ExePath;
            shortcut.Arguments = startMinimized ? TrayArg : "";
            shortcut.WorkingDirectory = Path.GetDirectoryName(ExePath) ?? "";
            shortcut.Description = "DMaster 下载器";
            shortcut.Save();

            var ok = File.Exists(ShortcutPath);
            Diag.Log($"autostart: startup shortcut {(ok ? "created" : "not created")}: {ShortcutPath}");
            return ok;
        }
        catch (Exception ex)
        {
            Diag.Log("autostart: shortcut failed: " + ex);
            return false;
        }
    }

    private static bool RemoveShortcut()
    {
        try
        {
            if (File.Exists(ShortcutPath)) File.Delete(ShortcutPath);
            return true;
        }
        catch (Exception ex)
        {
            Diag.Log("autostart: shortcut delete failed: " + ex.GetType().Name);
            return false;
        }
    }
}
