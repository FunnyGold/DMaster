using System.Reflection;

namespace DMaster.App;

public static class AppInfo
{
    private static readonly Assembly Asm = typeof(AppInfo).Assembly;

    /// <summary>程序集信息版本，形如 1.50.0+eebd82e…；没有 Git 历史时可能不带 +哈希。</summary>
    public static string InformationalVersion { get; } =
        Asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Trim() ?? "";

    public static string Version { get; } = ResolveVersion();
    public static string NumericVersion { get; } = Version.TrimStart('v');

    /// <summary>提交短哈希（最多 7 位）；信息版本里没有 +哈希时为空串。</summary>
    public static string Commit { get; } = ResolveCommit();

    /// <summary>界面展示用的构建号：解析不到提交哈希时显示「本地构建」。</summary>
    public static string CommitDisplay => Commit.Length > 0 ? Commit : "本地构建";

    private static string ResolveVersion()
    {
        var info = InformationalVersion;
        if (info.Length > 0)
        {
            var plus = info.IndexOf('+');
            return "v" + (plus > 0 ? info[..plus] : info);
        }

        var v = Asm.GetName().Version;
        return v == null ? "v1.0" : $"v{v.Major}.{v.Minor}";
    }

    private static string ResolveCommit()
    {
        var info = InformationalVersion;
        var plus = info.IndexOf('+');
        if (plus < 0 || plus == info.Length - 1) return "";

        var tail = info[(plus + 1)..].Trim();
        // SDK 可能给源版本附加 .dirty 之类的后缀：只取前面的十六进制提交哈希。
        var end = tail.IndexOfAny(new[] { '.', '-', ' ' });
        if (end >= 0) tail = tail[..end];
        if (tail.Length == 0) return "";

        foreach (var c in tail)
        {
            if (!Uri.IsHexDigit(c)) return "";
        }

        return tail.Length > 7 ? tail[..7] : tail;
    }
}
