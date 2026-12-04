using System.Reflection;

namespace DMaster.App;

public static class AppInfo
{
    public static string Version { get; } = Resolve();
    public static string NumericVersion { get; } = Version.TrimStart('v');

    private static string Resolve()
    {
        var asm = typeof(AppInfo).Assembly;

        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plus = info.IndexOf('+');
            return "v" + (plus > 0 ? info[..plus] : info);
        }

        var v = asm.GetName().Version;
        return v == null ? "v1.0" : $"v{v.Major}.{v.Minor}";
    }
}
