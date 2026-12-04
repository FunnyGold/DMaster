using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace DMaster.App;

/// <summary>一个可用的 ED2K 打开方式：系统关联，或者某个具体 exe。</summary>
public sealed class Ed2kChoice
{
    public string Display { get; init; } = "";
    public string Value { get; init; } = "";

    /// <summary>值是 "shell" 表示交给系统关联。</summary>
    public bool IsShell => Value == "shell";

    public override string ToString() => Display;

    public string? ExePath => IsShell || Value.Length == 0 ? null : Value;
}

/// <summary>发现本机可用的 ED2K 客户端，并负责把链接交给它们。</summary>
internal static class Ed2kClients
{
    public const string AskEveryTime = "";
    public const string ShellValue = "shell";

    /// <summary>设置页里的选项：每次询问 / 系统关联 / 检测到的程序。</summary>
    public static List<Ed2kChoice> BuildChoices(string? current)
    {
        var list = new List<Ed2kChoice>
        {
            new() { Display = "每次询问", Value = AskEveryTime }
        };

        if (Ed2kRunner.IsAvailable())
            list.Add(new Ed2kChoice { Display = "内置后台 eMule（DMaster 管理）", Value = "bundled" });

        var shellName = ShellHandlerName();
        if (shellName != null)
            list.Add(new Ed2kChoice { Display = $"系统关联（{shellName}）", Value = ShellValue });

        foreach (var client in Discover())
            list.Add(client);

        // 用户手选过、但现在检测不到的路径，也保留在列表里
        if (!string.IsNullOrEmpty(current) && current != ShellValue && !list.Any(c => c.Value == current))
            list.Add(new Ed2kChoice { Display = $"自定义（{Path.GetFileNameWithoutExtension(current)}）", Value = current });

        return list;
    }

    /// <summary>检测到的具体客户端（不含"每次询问/系统关联"）。</summary>
    public static List<Ed2kChoice> Discover()
    {
        var list = new List<Ed2kChoice>();

        // BitComet 电驴插件：plugin_emule\plugin_eMule.exe
        foreach (var dir in CandidateAppDirs("BitComet"))
        {
            var plugin = Path.Combine(dir, "plugin_emule", "plugin_eMule.exe");
            if (File.Exists(plugin))
            {
                list.Add(new Ed2kChoice { Display = "BitComet 电驴插件", Value = plugin });
                break;
            }
        }

        // eMule / aMule
        foreach (var name in new[] { "eMule", "aMule" })
        {
            foreach (var dir in CandidateAppDirs(name))
            {
                var exe = Path.Combine(dir, name + ".exe");
                if (File.Exists(exe))
                {
                    list.Add(new Ed2kChoice { Display = name, Value = exe });
                    goto next;
                }
            }

        next: ;
        }

        return list;
    }

    /// <summary>把链接交给选定的打开方式。返回 false 表示没成功。</summary>
    public static bool Launch(string value, string link, out string? error)
    {
        error = null;

        try
        {
            if (string.IsNullOrEmpty(value) || value == ShellValue)
            {
                Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
                return true;
            }

            Process.Start(new ProcessStartInfo(value, $"\"{link}\"") { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>系统里注册的 ed2k:// 处理器名字（迅雷、eMule…）。</summary>
    public static string? ShellHandlerName()
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey(@"Software\Classes\ed2k\shell\open\command");
                var command = key?.GetValue(null) as string;
                if (string.IsNullOrWhiteSpace(command)) continue;

                var match = System.Text.RegularExpressions.Regex.Match(command, "\"([^\"]+)\"");
                var path = match.Success ? match.Groups[1].Value : command.Split(' ')[0];
                var name = Path.GetFileNameWithoutExtension(path);
                return string.IsNullOrWhiteSpace(name) ? "外部程序" : name;
            }
            catch
            {
                // 读不到就当没有
            }
        }

        return null;
    }

    /// <summary>从卸载表 + 常见目录里找出某个程序的安装目录。</summary>
    private static IEnumerable<string> CandidateAppDirs(string appName)
    {
        var found = new List<string>();

        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (var sub in new[]
                     {
                         @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
                         @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
                     })
            {
                try
                {
                    using var root = hive.OpenSubKey(sub);
                    if (root == null) continue;

                    foreach (var name in root.GetSubKeyNames())
                    {
                        using var entry = root.OpenSubKey(name);
                        var display = entry?.GetValue("DisplayName") as string;
                        if (display == null || !display.Contains(appName, StringComparison.OrdinalIgnoreCase)) continue;

                        foreach (var key in new[] { "InstallLocation", "DisplayIcon" })
                        {
                            var value = entry?.GetValue(key) as string;
                            if (string.IsNullOrWhiteSpace(value)) continue;

                            value = value.Trim('"');
                            var dir = key == "DisplayIcon" ? Path.GetDirectoryName(value) : value;
                            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) found.Add(dir!);
                        }
                    }
                }
                catch
                {
                    // 个别卸载项读不动就跳过
                }
            }
        }

        foreach (var programFiles in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
                 })
        {
            if (string.IsNullOrEmpty(programFiles)) continue;
            var dir = Path.Combine(programFiles, appName);
            if (Directory.Exists(dir)) found.Add(dir);
        }

        return found.Distinct(StringComparer.OrdinalIgnoreCase);
    }
}
