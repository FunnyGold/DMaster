using System.IO;

namespace DMaster.App;

/// <summary>轻量诊断日志，写进数据目录的 diag.log（只用于排查，不影响正常使用）。</summary>
internal static class Diag
{
    private static readonly object Gate = new();

    public static void Log(string message)
    {
        try
        {
            lock (Gate)
            {
                var path = Path.Combine(DMaster.Core.DataPaths.Dir, "diag.log");
                File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {message}\r\n");
            }
        }
        catch
        {
            // 诊断失败就算了
        }
    }
}
