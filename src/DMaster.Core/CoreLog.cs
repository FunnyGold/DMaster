namespace DMaster.Core;

/// <summary>
/// 核心层统一的诊断出口：App 启动时把 <see cref="DownloadEngine.Log"/> 接到 data\diag.log，
/// 这里只是省掉每处都写判空。
/// </summary>
internal static class CoreLog
{
    public static void Note(string message)
    {
        try { DownloadEngine.Log?.Invoke(message); } catch { }
    }
}
