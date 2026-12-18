using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using DMaster.Core;

namespace DMaster.App;

/// <summary>
/// 自动更新安装助手计划（写入 %TEMP%\DMaster-update\apply-&lt;guid&gt;.json，由主进程交给独立的
/// `DMaster.exe --apply-update &lt;plan&gt;` 进程执行）。
/// </summary>
public sealed class UpdateApplyPlan
{
    /// <summary>"installer"（已安装版，运行 Inno Setup）或 "portable"（便携版，覆盖解压 zip）。</summary>
    public string Kind { get; set; } = "";

    /// <summary>启动助手的主进程 PID；助手会等待它退出后再动文件。</summary>
    public int ParentProcessId { get; set; }

    public string PackagePath { get; set; } = "";

    public string InstallDirectory { get; set; } = "";

    public string PackageSha256 { get; set; } = "";

    public long PackageSize { get; set; }

    public string InstallerLogPath { get; set; } = "";

    public string ApplyLogPath { get; set; } = "";

    public bool IsPortable => string.Equals(Kind, "portable", StringComparison.OrdinalIgnoreCase);

    public bool IsInstaller => string.Equals(Kind, "installer", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 自动更新安装助手。主进程写计划文件并启动自身 `--apply-update &lt;plan&gt;` 后退出；
/// 助手在 App.OnStartup 最前面、单实例互斥锁之前运行，等待主进程退出后安装/覆盖并重新拉起 DMaster。
/// 不弹主窗、不建托盘、不拿单实例锁；成功退出码 0，失败非 0。
/// </summary>
public static class UpdateApplyHelper
{
    public const string CommandLineSwitch = "--apply-update";
    public const string WorkFolderName = "DMaster-update";
    public const string ApplyLogFileName = "apply-update.log";

    /// <summary>测试时可设为 1 以跳过 MessageBox（仍写日志、退出码与拉起原程序的行为不变）。</summary>
    public const string NoUiEnvironmentVariable = "DMASTER_UPDATE_HELPER_NO_UI";

    /// <summary>由主进程给“复制到临时目录的助手”设置；只有这种进程才会安排退出后自删。</summary>
    public const string HelperCopyEnvironmentVariable = "DMASTER_UPDATE_HELPER_COPY";

    private const int ParentWaitTimeoutMs = 30000;

    private static readonly JsonSerializerOptions PlanJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string WorkDirectory => Path.Combine(Path.GetTempPath(), WorkFolderName);

    public static string DefaultApplyLogPath => Path.Combine(WorkDirectory, ApplyLogFileName);

    /// <summary>
    /// 主进程调用：写计划文件并启动自身作为独立 helper。成功只代表 helper 进程已启动，
    /// 调用方应在返回 true 后正常设置退出标志并关闭主窗口。
    /// </summary>
    public static bool TryStart(UpdateInfo info, string packagePath, bool isPortable, out string error)
    {
        error = "";
        string? planPath = null;
        try
        {
            if (info is null)
            {
                error = "更新信息为空。";
                return false;
            }

            var sha = isPortable ? info.PortableSha256 : info.Sha256;
            var size = isPortable ? info.PortableSize : info.Size;

            if (isPortable && !info.HasPortablePackage)
            {
                error = "当前是便携版，但更新清单缺少便携包信息（portableUrl / portableSha256 / portableSize）。";
                return false;
            }

            if (string.IsNullOrWhiteSpace(sha) || size < 0)
            {
                error = "更新清单缺少有效的校验信息，无法启动更新助手。";
                return false;
            }

            if (string.IsNullOrWhiteSpace(packagePath) || !File.Exists(packagePath))
            {
                error = "更新包文件不存在：" + packagePath;
                return false;
            }

            var installDir = UpdateService.NormalizeDirectory(AppContext.BaseDirectory);
            if (installDir.Length == 0)
            {
                error = "无法确定当前安装目录。";
                return false;
            }

            var workDir = WorkDirectory;
            Directory.CreateDirectory(workDir);

            var id = Guid.NewGuid().ToString("N");
            CleanupOldHelperCopies(workDir);
            planPath = Path.Combine(workDir, $"apply-{id}.json");
            var plan = new UpdateApplyPlan
            {
                Kind = isPortable ? "portable" : "installer",
                ParentProcessId = Environment.ProcessId,
                PackagePath = Path.GetFullPath(packagePath),
                InstallDirectory = installDir,
                PackageSha256 = sha,
                PackageSize = size,
                InstallerLogPath = Path.Combine(workDir, $"installer-{id}.log"),
                ApplyLogPath = Path.Combine(workDir, ApplyLogFileName)
            };

            var json = JsonSerializer.Serialize(plan, PlanJsonOptions);
            File.WriteAllText(planPath, json, new UTF8Encoding(false));

            var self = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(self) || !File.Exists(self))
                self = Path.Combine(AppContext.BaseDirectory, "DMaster.exe");
            if (!File.Exists(self))
            {
                error = "找不到当前程序文件，无法启动更新助手：" + self;
                TryDeleteFile(planPath);
                return false;
            }

            // 关键：助手不能继续从待替换的安装目录里运行。否则 installer 的 Restart Manager
            // 会把正在等待安装结束的助手本身当成占用文件的程序，等待 30 秒后退出码 5。
            // 先把当前单文件程序复制到临时目录，再从副本启动助手；安装目录里就不会再有本进程的锁。
            var helperPath = Path.Combine(workDir, $"helper-{id}.exe");
            try
            {
                File.Copy(self, helperPath, overwrite: false);
            }
            catch (Exception ex)
            {
                error = "无法准备更新助手副本：" + ex.Message;
                TryDeleteFile(planPath);
                Diag.Log("[update] 准备更新助手副本失败：" + ex);
                return false;
            }

            var psi = new ProcessStartInfo
            {
                FileName = helperPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = workDir
            };
            psi.EnvironmentVariables[HelperCopyEnvironmentVariable] = "1";
            psi.ArgumentList.Add(CommandLineSwitch);
            psi.ArgumentList.Add(planPath);

            var process = Process.Start(psi);
            if (process is null)
            {
                error = "未能启动更新助手进程。";
                TryDeleteFile(planPath);
                TryDeleteFile(helperPath);
                return false;
            }

            Diag.Log($"[update] 已启动更新助手 PID={process.Id}，副本={helperPath}，类型={(isPortable ? "portable" : "installer")}，计划={planPath}");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            if (!string.IsNullOrEmpty(planPath)) TryDeleteFile(planPath);
            Diag.Log("[update] 启动更新助手失败：" + ex);
            return false;
        }
    }

    /// <summary>
    /// 清理以前更新遗留的助手副本（正在运行或被占用的会失败，忽略即可）。
    /// 只碰临时更新目录里本程序生成的 helper-*.exe。
    /// </summary>
    private static void CleanupOldHelperCopies(string workDir)
    {
        try
        {
            foreach (var path in Directory.EnumerateFiles(workDir, "helper-*.exe"))
                TryDeleteFile(path);
        }
        catch
        {
            // 清理失败不影响本次更新
        }
    }

    /// <summary>由助手进程在退出前安排删除自己的临时副本，避免长期占用几十/上百 MB。</summary>
    public static void ScheduleSelfCleanup()
    {
        try
        {
            var self = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(self) || !File.Exists(self)) return;

            var workDir = UpdateService.NormalizeDirectory(WorkDirectory);
            var selfDir = UpdateService.NormalizeDirectory(Path.GetDirectoryName(self) ?? "");
            var selfName = Path.GetFileName(self);
            if (!string.Equals(selfDir, workDir, StringComparison.OrdinalIgnoreCase) ||
                !selfName.StartsWith("helper-", StringComparison.OrdinalIgnoreCase))
                return;

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c ping 127.0.0.1 -n 3 >nul & del /f /q \"{self}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = workDir
            };
            Process.Start(psi)?.Dispose();
        }
        catch
        {
            // 自删只是清理优化；失败不影响更新结果
        }
    }

    /// <summary>构造安装程序参数：用 ArgumentList 逐项传入，路径含空格时由 .NET 负责转义，不经过 cmd。</summary>
    public static IReadOnlyList<string> BuildInstallerArguments(string installDirectory, string installerLogPath)
        => new[]
        {
            "/VERYSILENT",
            "/SUPPRESSMSGBOXES",
            "/NORESTART",
            "/CLOSEAPPLICATIONS",
            "/DIR=" + installDirectory,
            "/LOG=" + installerLogPath
        };

    /// <summary>
    /// App.OnStartup 最前面调用。若命令行带 --apply-update，则同步执行助手并返回退出码；
    /// 否则返回 null，继续正常启动流程。
    /// </summary>
    public static int? TryHandleCommandLine(string[] args)
    {
        if (args is null || args.Length == 0) return null;

        var index = -1;
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], CommandLineSwitch, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }

        if (index < 0) return null;

        if (index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
        {
            var logPath = DefaultApplyLogPath;
            Log(logPath, "更新助手启动失败：缺少 --apply-update <plan> 参数");
            ShowFailure("更新助手参数不完整：缺少计划文件路径。", logPath);
            return 2;
        }

        try
        {
            return Run(args[index + 1]);
        }
        catch (Exception ex)
        {
            var logPath = DefaultApplyLogPath;
            Log(logPath, "更新助手未处理异常：" + ex);
            ShowFailure("更新助手出现未处理异常：" + ex.Message, logPath);
            return 1;
        }
    }

    private static int Run(string planPath)
    {
        var logPath = DefaultApplyLogPath;
        UpdateApplyPlan? plan;

        try
        {
            planPath = Path.GetFullPath(planPath);
            if (!File.Exists(planPath))
                throw new FileNotFoundException("找不到更新计划文件", planPath);

            var json = File.ReadAllText(planPath, Encoding.UTF8);
            plan = JsonSerializer.Deserialize<UpdateApplyPlan>(json, PlanJsonOptions);
            if (plan is null)
                throw new InvalidDataException("更新计划文件内容为空");

            if (!string.IsNullOrWhiteSpace(plan.ApplyLogPath) && Path.IsPathFullyQualified(plan.ApplyLogPath))
                logPath = Path.GetFullPath(plan.ApplyLogPath);
        }
        catch (Exception ex)
        {
            Log(logPath, "读取更新计划失败：" + ex.Message);
            ShowFailure("读取更新计划失败：" + ex.Message, logPath);
            return 2;
        }

        Log(logPath, "=== DMaster 更新助手启动 ===");
        Log(logPath, $"计划文件：{planPath}");
        Log(logPath, $"类型：{plan.Kind}；主进程 PID：{plan.ParentProcessId}；安装目录：{plan.InstallDirectory}");
        Log(logPath, $"更新包：{plan.PackagePath}（{plan.PackageSize} 字节，SHA-256 {plan.PackageSha256}）");

        WaitForParentExit(plan.ParentProcessId, logPath);

        var validationError = ValidatePlan(plan);
        if (validationError != null)
        {
            Log(logPath, "更新计划校验失败：" + validationError);
            return FailAndRelaunch(plan, logPath, "更新计划无效：" + validationError, 2);
        }

        try
        {
            return plan.IsInstaller
                ? ApplyInstaller(plan, logPath)
                : ApplyPortable(plan, logPath);
        }
        catch (Exception ex)
        {
            Log(logPath, "更新助手处理异常：" + ex);
            return FailAndRelaunch(plan, logPath, "更新过程中出现异常：" + ex.Message, 1);
        }
    }

    private static string? ValidatePlan(UpdateApplyPlan plan)
    {
        if (!plan.IsInstaller && !plan.IsPortable)
            return $"未知的更新类型：{plan.Kind}";

        var installDir = UpdateService.NormalizeDirectory(plan.InstallDirectory);
        if (installDir.Length == 0 || !Path.IsPathFullyQualified(plan.InstallDirectory))
            return "安装目录无效：" + plan.InstallDirectory;
        if (!Directory.Exists(installDir))
            return "安装目录不存在：" + installDir;
        plan.InstallDirectory = installDir;

        if (string.IsNullOrWhiteSpace(plan.PackagePath) || !Path.IsPathFullyQualified(plan.PackagePath))
            return "更新包路径无效：" + plan.PackagePath;
        plan.PackagePath = Path.GetFullPath(plan.PackagePath);

        if (!IsValidSha256(plan.PackageSha256))
            return "更新包 SHA-256 缺失或格式不正确";
        if (plan.PackageSize < 0)
            return "更新包大小无效";

        if (!plan.IsInstaller)
            return null;

        if (string.IsNullOrWhiteSpace(plan.InstallerLogPath))
        {
            plan.InstallerLogPath = Path.Combine(WorkDirectory, $"installer-{Guid.NewGuid():N}.log");
        }
        else
        {
            if (!Path.IsPathFullyQualified(plan.InstallerLogPath))
                return "安装日志路径无效：" + plan.InstallerLogPath;
            plan.InstallerLogPath = Path.GetFullPath(plan.InstallerLogPath);
        }

        return null;
    }

    private static void WaitForParentExit(int parentPid, string logPath)
    {
        if (parentPid <= 0 || parentPid == Environment.ProcessId)
        {
            Log(logPath, "未提供有效的主进程 PID，跳过等待。");
            return;
        }

        try
        {
            using var parent = Process.GetProcessById(parentPid);
            Log(logPath, $"等待主进程 PID={parentPid} 退出（最多 {ParentWaitTimeoutMs / 1000} 秒）…");
            if (parent.WaitForExit(ParentWaitTimeoutMs))
                Log(logPath, "主进程已退出。");
            else
                Log(logPath, $"等待主进程超时（{ParentWaitTimeoutMs / 1000} 秒），继续执行更新。");
        }
        catch (ArgumentException)
        {
            Log(logPath, "主进程已不存在，继续执行更新。");
        }
        catch (Exception ex)
        {
            Log(logPath, "等待主进程时出现异常（继续执行更新）：" + ex.Message);
        }
    }

    private static int ApplyInstaller(UpdateApplyPlan plan, string logPath)
    {
        var installDir = plan.InstallDirectory;
        var targetExe = Path.Combine(installDir, "DMaster.exe");

        try
        {
            if (!VerifyPackage(plan, logPath, out var verifyError))
            {
                Log(logPath, "安装包校验失败：" + verifyError);
                return FailAndRelaunch(plan, logPath, "安装包校验失败：" + verifyError, 1);
            }

            var installerLog = plan.InstallerLogPath;
            var installerLogDir = Path.GetDirectoryName(installerLog);
            if (!string.IsNullOrEmpty(installerLogDir)) Directory.CreateDirectory(installerLogDir);

            var psi = new ProcessStartInfo
            {
                FileName = plan.PackagePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(plan.PackagePath) ?? installDir
            };
            foreach (var arg in BuildInstallerArguments(installDir, installerLog))
                psi.ArgumentList.Add(arg);

            Log(logPath, "启动安装程序：" + plan.PackagePath);
            Log(logPath, "安装参数：" + string.Join(" ", psi.ArgumentList.Select(QuoteForLog)));
            Log(logPath, "安装程序日志：" + installerLog);

            int exitCode;
            using (var process = Process.Start(psi))
            {
                if (process is null)
                    throw new InvalidOperationException("无法启动安装程序进程");
                process.WaitForExit();
                exitCode = process.ExitCode;
            }

            Log(logPath, $"安装程序退出码：{exitCode}");
            if (exitCode != 0 && exitCode != 3010)
            {
                return FailAndRelaunch(plan, logPath,
                    $"安装程序返回失败退出码 {exitCode}（安装日志：{installerLog}）", 1);
            }

            if (!File.Exists(targetExe))
            {
                return FailAndRelaunch(plan, logPath,
                    $"安装程序已结束（退出码 {exitCode}），但安装目录中找不到 DMaster.exe：{targetExe}", 1);
            }

            Log(logPath, $"安装程序成功（退出码 {exitCode}），准备启动新版本：{targetExe}");
            return LaunchAfterSuccess(targetExe, installDir, logPath);
        }
        catch (Exception ex)
        {
            Log(logPath, "已安装版更新异常：" + ex);
            return FailAndRelaunch(plan, logPath, "安装失败：" + ex.Message, 1);
        }
    }

    private static int ApplyPortable(UpdateApplyPlan plan, string logPath)
    {
        var installDir = plan.InstallDirectory;
        var targetExe = Path.Combine(installDir, "DMaster.exe");
        string? stageDir = null;
        string? backupDir = null;
        var copyStarted = false;

        try
        {
            if (!VerifyPackage(plan, logPath, out var verifyError))
            {
                Log(logPath, "便携包校验失败：" + verifyError);
                return FailAndRelaunch(plan, logPath, "便携更新包校验失败：" + verifyError, 1);
            }

            if (!File.Exists(targetExe))
            {
                return FailAndRelaunch(plan, logPath,
                    "安装目录中找不到原程序 DMaster.exe，无法安全更新：" + targetExe, 1);
            }

            var workId = Guid.NewGuid().ToString("N");
            stageDir = Path.Combine(WorkDirectory, "stage-" + workId);
            Directory.CreateDirectory(stageDir);

            using (var archive = ZipFile.OpenRead(plan.PackagePath))
            {
                var entryError = ValidateZipEntries(archive, stageDir);
                if (entryError != null)
                {
                    Log(logPath, "便携包内容校验失败：" + entryError);
                    return FailAndRelaunch(plan, logPath, "便携更新包内容不安全或无效：" + entryError, 1);
                }
            }

            ZipFile.ExtractToDirectory(plan.PackagePath, stageDir, overwriteFiles: true);
            if (!File.Exists(Path.Combine(stageDir, "DMaster.exe")))
            {
                Log(logPath, "便携包中缺少 DMaster.exe");
                return FailAndRelaunch(plan, logPath, "便携更新包中缺少 DMaster.exe，已中止更新。", 1);
            }

            backupDir = Path.Combine(WorkDirectory, "backup-" + workId);
            Directory.CreateDirectory(backupDir);
            var backupPath = Path.Combine(backupDir, "DMaster.exe");
            File.Copy(targetExe, backupPath, overwrite: true);

            copyStarted = true;
            Log(logPath, $"开始覆盖便携版文件：{stageDir} -> {installDir}（保留 data/downloads 等非包内容）");
            CopyDirectory(stageDir, installDir);
            if (!File.Exists(targetExe))
                throw new IOException("覆盖后未找到 DMaster.exe");

            Log(logPath, "便携版文件覆盖完成，更新成功。");
            return LaunchAfterSuccess(targetExe, installDir, logPath);
        }
        catch (Exception ex)
        {
            Log(logPath, "便携版更新失败：" + ex);

            if (copyStarted && !string.IsNullOrEmpty(backupDir))
                RestoreOriginalExe(Path.Combine(backupDir, "DMaster.exe"), targetExe, logPath);

            return FailAndRelaunch(plan, logPath, "便携版更新失败：" + ex.Message, 1);
        }
        finally
        {
            TryDeleteDirectory(stageDir, logPath);
            TryDeleteDirectory(backupDir, logPath);
        }
    }

    private static bool VerifyPackage(UpdateApplyPlan plan, string logPath, out string error)
    {
        error = "";
        try
        {
            var file = new FileInfo(plan.PackagePath);
            if (!file.Exists)
            {
                error = "更新包不存在：" + plan.PackagePath;
                return false;
            }

            if (plan.PackageSize > 0 && file.Length != plan.PackageSize)
            {
                error = $"更新包大小不一致（期望 {plan.PackageSize} 字节，实际 {file.Length} 字节）";
                return false;
            }

            if (!IsValidSha256(plan.PackageSha256))
            {
                error = "更新包缺少有效的 SHA-256";
                return false;
            }

            string actualHash;
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(plan.PackagePath))
            {
                actualHash = Convert.ToHexString(sha.ComputeHash(stream));
            }

            if (!string.Equals(actualHash, plan.PackageSha256, StringComparison.OrdinalIgnoreCase))
            {
                error = "更新包 SHA-256 与清单不一致";
                return false;
            }

            Log(logPath, $"更新包校验通过：{plan.PackagePath}（{file.Length} 字节，SHA-256 {actualHash.ToLowerInvariant()}）");
            return true;
        }
        catch (Exception ex)
        {
            error = "校验更新包失败：" + ex.Message;
            return false;
        }
    }

    private static string? ValidateZipEntries(ZipArchive archive, string stageDir)
    {
        var root = Path.GetFullPath(stageDir);
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.FullName)) continue;

            var name = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(name) || name.StartsWith("\\", StringComparison.Ordinal) || name.Contains(':'))
                return "包内路径不是相对路径：" + entry.FullName;

            var combined = Path.GetFullPath(Path.Combine(root, name));
            if (!combined.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(combined, root, StringComparison.OrdinalIgnoreCase))
                return "包内路径越界：" + entry.FullName;

            var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000)
                return "包内不允许符号链接：" + entry.FullName;
        }

        return null;
    }

    private static void CopyDirectory(string sourceDir, string targetDir)
    {
        foreach (var sourceFile in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceDir, sourceFile);
            var destFile = Path.Combine(targetDir, relative);
            var destDir = Path.GetDirectoryName(destFile);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

            if (File.Exists(destFile))
            {
                var attributes = File.GetAttributes(destFile);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(destFile, attributes & ~FileAttributes.ReadOnly);
            }

            File.Copy(sourceFile, destFile, overwrite: true);
        }
    }

    private static void RestoreOriginalExe(string backupPath, string targetExe, string logPath)
    {
        try
        {
            if (!File.Exists(backupPath))
            {
                Log(logPath, "无法恢复原程序：备份文件不存在。");
                return;
            }

            File.Copy(backupPath, targetExe, overwrite: true);
            Log(logPath, "已恢复原 DMaster.exe：" + targetExe);
        }
        catch (Exception ex)
        {
            Log(logPath, "恢复原 DMaster.exe 失败：" + ex);
        }
    }

    private static int LaunchAfterSuccess(string targetExe, string workingDirectory, string logPath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = targetExe,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false
            };
            var process = Process.Start(psi);
            if (process is null)
                throw new InvalidOperationException("Process.Start 未返回进程");

            Log(logPath, $"已启动新版本程序：{targetExe}（PID={process.Id}）");
            return 0;
        }
        catch (Exception ex)
        {
            Log(logPath, "更新已完成，但启动新版本失败：" + ex);
            ShowFailure("更新已完成，但无法启动新版程序：" + ex.Message, logPath);
            return 1;
        }
    }

    private static int FailAndRelaunch(UpdateApplyPlan plan, string logPath, string reason, int exitCode)
    {
        Log(logPath, "更新失败：" + reason);
        TryLaunchOriginal(plan, logPath);
        ShowFailure(reason, logPath);
        return exitCode;
    }

    private static void TryLaunchOriginal(UpdateApplyPlan plan, string logPath)
    {
        try
        {
            var dir = UpdateService.NormalizeDirectory(plan.InstallDirectory);
            if (dir.Length == 0)
            {
                Log(logPath, "无法启动原程序：安装目录无效。");
                return;
            }

            var exe = Path.Combine(dir, "DMaster.exe");
            if (!File.Exists(exe))
            {
                Log(logPath, "无法启动原程序：找不到 " + exe);
                return;
            }

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = dir,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            var process = Process.Start(psi);
            Log(logPath, $"已重新启动原版本程序：{exe}（PID={process?.Id.ToString() ?? "未知"}）");
        }
        catch (Exception ex)
        {
            Log(logPath, "启动原版本程序失败：" + ex);
        }
    }

    private static void ShowFailure(string reason, string logPath)
    {
        if (string.Equals(Environment.GetEnvironmentVariable(NoUiEnvironmentVariable), "1", StringComparison.Ordinal))
            return;

        try
        {
            MessageBox.Show(
                "自动更新没有完成。\n\n" + reason + "\n\n日志文件：\n" + logPath,
                "DMaster 更新失败",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch
        {
            // 交互桌面不可用时也不能让助手卡死；日志与退出码仍可用
        }
    }

    private static void Log(string logPath, string message)
    {
        try
        {
            var dir = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}\r\n";
            File.AppendAllText(logPath, line, new UTF8Encoding(false));
        }
        catch
        {
            // 日志写入失败不能掩盖真实错误或阻止恢复原程序
        }
    }

    private static void TryDeleteDirectory(string? dir, string logPath)
    {
        if (string.IsNullOrEmpty(dir)) return;
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex)
        {
            Log(logPath, $"清理临时目录失败（不影响更新结果）：{dir}：{ex.Message}");
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 忽略清理失败
        }
    }

    private static string QuoteForLog(string arg)
        => arg.Contains(' ') ? "\"" + arg + "\"" : arg;

    private static bool IsValidSha256(string? value)
    {
        if (value is null || value.Length != 64) return false;

        foreach (var c in value)
        {
            if (c is >= '0' and <= '9') continue;
            if (c is >= 'a' and <= 'f') continue;
            if (c is >= 'A' and <= 'F') continue;
            return false;
        }

        return true;
    }
}
