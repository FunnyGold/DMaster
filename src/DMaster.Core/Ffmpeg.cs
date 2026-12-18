using System.Diagnostics;

namespace DMaster.Core;

/// <summary>
/// ffmpeg 辅助：DASH 的音视频是两条独立的轨，下完是两个文件。
/// 机器上装了 ffmpeg 就自动合并成一个 mp4，没装就保持两个文件（README 里有手动命令）。
/// </summary>
public static class Ffmpeg
{
    private const string OverrideVariable = "DMASTER_FFMPEG";

    /// <summary>找一个可用的 ffmpeg：环境变量 → exe 同目录 → PATH。</summary>
    public static string? Locate()
    {
        var custom = Environment.GetEnvironmentVariable(OverrideVariable);
        if (!string.IsNullOrWhiteSpace(custom) && File.Exists(custom)) return custom;

        foreach (var dir in new[]
                 {
                     AppContext.BaseDirectory,
                     Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? ""
                 })
        {
            if (string.IsNullOrEmpty(dir)) continue;

            var candidate = Path.Combine(dir, "ffmpeg.exe");
            if (File.Exists(candidate)) return candidate;
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";

        foreach (var part in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(part.Trim().Trim('"'), "ffmpeg.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // 非法路径段，跳过
            }
        }

        return null;
    }

    /// <summary>把视频轨和音频轨无损合并成 outputPath（不重新编码）。</summary>
    public static Task<(bool Ok, string Error)> MergeAsync(
        string ffmpeg, string videoPath, string audioPath, string outputPath, CancellationToken ct)
        => RunAsync(ffmpeg, outputPath, ct,
            "-y", "-hide_banner", "-loglevel", "error",
            "-i", videoPath,
            "-i", audioPath,
            "-c", "copy",
            "-map", "0:v:0?",
            "-map", "1:a:0?");

    /// <summary>把 TS 之类的容器无损转成 mp4（不重新编码，AAC 加 adtstoasc 修正）。</summary>
    public static Task<(bool Ok, string Error)> RemuxAsync(
        string ffmpeg, string inputPath, string outputPath, CancellationToken ct)
        => RunAsync(ffmpeg, outputPath, ct,
            "-y", "-hide_banner", "-loglevel", "error",
            "-i", inputPath,
            "-c", "copy",
            "-bsf:a", "aac_adtstoasc");

    /// <summary>
    /// 在目标目录里创建一个只属于本次任务的空临时输出文件，返回完整路径。
    /// 用 FileMode.CreateNew + 随机 GUID 保证不会复用或覆盖目录里已有的文件；
    /// 调用方成功后再落位，失败/取消时只删除这个由本次任务创建的临时文件。
    /// </summary>
    internal static string CreateExclusiveTempFile(string folder, string extension)
    {
        if (string.IsNullOrEmpty(folder)) folder = ".";
        Directory.CreateDirectory(folder);

        for (var i = 0; i < 16; i++)
        {
            var path = Path.Combine(folder, $".dmaster-{Guid.NewGuid():N}.tmp{extension}");
            try
            {
                using var _ = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                return path;
            }
            catch (IOException) when (File.Exists(path))
            {
                // 极小概率撞名，换一个 GUID 重试
            }
        }

        throw new IOException("无法创建 ffmpeg 的临时输出文件");
    }

    private static async Task<(bool Ok, string Error)> RunAsync(
        string ffmpeg, string outputPath, CancellationToken ct, params string[] arguments)
    {
        var psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (var arg in arguments) psi.ArgumentList.Add(arg);
        psi.ArgumentList.Add(outputPath);

        try
        {
            using var process = Process.Start(psi);
            if (process is null) return (false, "无法启动 ffmpeg");

            var stderr = process.StandardError.ReadToEndAsync(ct);
            _ = process.StandardOutput.ReadToEndAsync(ct);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));

            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                // 等进程真正退出再返回/抛出，避免调用方清理临时文件时还被 ffmpeg 占用
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); } catch { }

                if (ct.IsCancellationRequested) throw;

                return (false, "合并超时");
            }

            var message = (await stderr).Trim();

            if (process.ExitCode != 0)
                return (false, message.Length > 0 ? message : $"ffmpeg 退出码 {process.ExitCode}");

            if (!File.Exists(outputPath) || new FileInfo(outputPath).Length == 0)
                return (false, "ffmpeg 没有产生输出文件");

            return (true, "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
