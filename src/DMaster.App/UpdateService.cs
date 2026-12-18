using System.IO;
using System.Reflection;
using DMaster.Core;
using Microsoft.Win32;

namespace DMaster.App;

/// <summary>版本信息、更新清单地址与安装形态判断的小工具。</summary>
public static class UpdateService
{
    /// <summary>Inno Setup 写入 HKCU Uninstall 的注册表键名（AppId + _is1）。</summary>
    public const string InstalledAppId = "{8F3A2C71-4D5B-4E9A-9C1D-7B6E5A2F8D34}_is1";

    private const string UninstallRegistryPath =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + InstalledAppId;

    public static Version CurrentVersion
        => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0, 0);

    public static string VersionText => "v" + CurrentVersion.ToString(3);

    public static string FeedUrl(AppSettings settings)
        => ResolveFeedUrl(settings.UpdateFeedUrl);

    /// <summary>把界面/设置里的更新源文本规范化：留空时回退到默认清单地址。</summary>
    public static string ResolveFeedUrl(string? configuredFeed)
        => string.IsNullOrWhiteSpace(configuredFeed)
            ? AppSettings.DefaultUpdateFeed
            : configuredFeed.Trim();

    /// <summary>
    /// 判断当前进程是否运行在「已安装版」目录：
    /// 1) 当前目录等于 %LOCALAPPDATA%\Programs\DMaster；或
    /// 2) HKCU Uninstall\{AppId}_is1 的 InstallLocation 与当前目录一致。
    /// 其余情况（包括开发目录、便携目录、绿色版）都视为便携版。
    /// 读取注册表失败时按便携版处理，不抛出异常。
    /// </summary>
    public static bool IsInstalledCopy()
        => IsInstalledCopy(AppContext.BaseDirectory, GetLocalAppDataPath(), ReadRegisteredInstallLocation);

    /// <summary>
    /// 可测试重载：显式指定当前目录、LOCALAPPDATA 与注册表 InstallLocation 读取函数。
    /// 参数缺失/读取失败时均安全回退为「便携版」。
    /// </summary>
    public static bool IsInstalledCopy(string baseDirectory, string? localAppData, Func<string?>? readInstallLocation = null)
    {
        var current = NormalizeDirectory(baseDirectory);
        if (current.Length == 0) return false;

        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var defaultInstalled = NormalizeDirectory(Path.Combine(localAppData, "Programs", "DMaster"));
            if (defaultInstalled.Length > 0 && PathEquals(current, defaultInstalled))
                return true;
        }

        string? registered;
        try
        {
            registered = (readInstallLocation ?? ReadRegisteredInstallLocation)();
        }
        catch
        {
            registered = null;
        }

        if (string.IsNullOrWhiteSpace(registered)) return false;

        var registeredDir = NormalizeDirectory(registered);
        return registeredDir.Length > 0 && PathEquals(current, registeredDir);
    }

    /// <summary>路径规范化：去首尾空白/引号与尾部分隔符，并转为绝对路径；失败返回空串。</summary>
    public static string NormalizeDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var trimmed = path.Trim().Trim('"').Trim();
        if (trimmed.Length == 0) return "";

        try
        {
            var full = Path.GetFullPath(trimmed);
            return Path.TrimEndingDirectorySeparator(full);
        }
        catch
        {
            return "";
        }
    }

    private static bool PathEquals(string normalizedA, string normalizedB)
        => normalizedA.Length > 0
           && normalizedB.Length > 0
           && string.Equals(normalizedA, normalizedB, StringComparison.OrdinalIgnoreCase);

    private static string GetLocalAppDataPath()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(folder)) return folder;
        return Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "";
    }

    private static string? ReadRegisteredInstallLocation()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallRegistryPath, writable: false);
            return key?.GetValue("InstallLocation") as string;
        }
        catch
        {
            // 注册表不可读（策略/权限/平台）时不影响更新，按非安装目录处理
            return null;
        }
    }
}
