#requires -Version 5.1
<#
DMaster 本地 UI 冒烟（不联网、不改真实安装/下载）：
  powershell -NoProfile -ExecutionPolicy Bypass -File tools\DMaster.UiSmoke.ps1
做四件事：
  1. 在 tools\DMaster.SmokeTest\bin\Release\net10.0\uismoke 下建隔离副本和假任务；
  2. UIA 校验主窗关键控件/四行任务/有选中项后按钮启用，三个宽度无越界控件；
  3. 打开设置页，验证 10 组导航（含快捷键页默认值与关于页）+ 切深色（保存持久化）+ 再切回浅色；
  4. 检查 diag.log 无未处理异常，停掉并清理自己的隔离副本。
#>
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\dist\DMaster.exe'),
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class DMUiNative
{
    public delegate bool EnumProc(IntPtr h, IntPtr p);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr p);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    public struct RECT { public int L, T, R, B; }

    public static string[] VisibleWindows(uint pid)
    {
        var list = new List<string>();
        EnumWindows((h, p) =>
        {
            uint q; GetWindowThreadProcessId(h, out q);
            if (q == pid && IsWindowVisible(h))
            {
                var sb = new StringBuilder(512); GetWindowText(h, sb, 512);
                RECT r; GetWindowRect(h, out r);
                list.Add(h.ToInt64() + "|" + sb.ToString() + "|" + r.L + "|" + r.T + "|" + r.R + "|" + r.B);
            }
            return true;
        }, IntPtr.Zero);
        return list.ToArray();
    }

    public static bool SaveWindowPng(IntPtr h, string path)
    {
        RECT r; GetWindowRect(h, out r);
        int w = r.R - r.L, ht = r.B - r.T;
        if (w <= 0 || ht <= 0) return false;
        using (var bmp = new System.Drawing.Bitmap(w, ht))
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            IntPtr hdc = g.GetHdc();
            bool ok;
            try { ok = PrintWindow(h, hdc, 2); } finally { g.ReleaseHdc(hdc); }
            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            return ok;
        }
    }
}
'@ -ReferencedAssemblies System.Drawing

$script:pass = 0
function Assert-True($cond, [string]$msg) {
    if (-not $cond) { throw "ASSERT FAILED: $msg" }
    $script:pass++
    Write-Host "  OK  $msg"
}

function Get-ProcessCopy {
    param([string]$Path)
    @(Get-Process DMaster -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $Path })
}

function Find-ByAutomationId($root, [string]$id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

function Get-TextBoxValue($root, [string]$id) {
    $el = Find-ByAutomationId $root $id
    if ($null -eq $el) { return $null }
    try {
        $vp = $el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
        return $vp.Current.Value
    } catch {
        return $el.Current.Name
    }
}

function Get-All($root) {
    return $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
}

function Get-VisibleWindowInfo([int]$ProcessId, [string]$Title) {
    $deadline = (Get-Date).AddSeconds(10)
    do {
        foreach ($line in [DMUiNative]::VisibleWindows([uint32]$ProcessId)) {
            $p = $line.Split('|')
            if ($p[1] -eq $Title) { return $p }
        }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    return $null
}

function Invoke-Element($el) {
    if ($null -eq $el) { throw 'element not found for Invoke' }
    $pat = $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $pat.Invoke()
}

function Scroll-PageToBottom($root, [string]$id) {
    # 设置页内容在 ScrollViewer 里，下面的诊断/许可证控件需要先滚到底才在可视区域内。
    $el = Find-ByAutomationId $root $id
    if ($null -eq $el) { return $false }
    try {
        $sp = $el.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        if (-not $sp.Current.VerticallyScrollable) { return $false }
        $sp.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 100)
        return $true
    } catch {
        return $false
    }
}

function Assert-ControlsInsideWindow($root, [string]$label, [switch]$HorizontalOnly) {
    $wr = $root.Current.BoundingRectangle
    $bad = @()
    $all = Get-All $root
    foreach ($e in $all) {
        try {
            $c = $e.Current
            if ($c.IsOffscreen) { continue }
            $r = $c.BoundingRectangle
            if ($r.Width -le 0 -or $r.Height -le 0) { continue }
            $verticalBad = (-not $HorizontalOnly) -and ($r.Top -lt $wr.Top - 1 -or $r.Bottom -gt $wr.Bottom + 1)
            if ($r.Left -lt $wr.Left - 1 -or $r.Right -gt $wr.Right + 1 -or $verticalBad) {
                $bad += ("{0}[{1}] {2},{3}-{4},{5}" -f $c.ControlType.ProgrammaticName, $c.Name, [int]$r.Left, [int]$r.Top, [int]$r.Right, [int]$r.Bottom)
            }
        } catch {}
    }
    if ($bad.Count -gt 0) { Write-Host ($bad | Select-Object -First 8 | Out-String); throw "$label 有控件越出窗口边界" }
}

function Select-NavItem($settingsRoot, [string]$name) {
    $all = Get-All $settingsRoot
    foreach ($e in $all) {
        try {
            if ($e.Current.Name -eq $name -and $e.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem') {
                $e.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
                return
            }
        } catch {}
    }
    throw "设置页找不到导航项 $name"
}

function Toggle-DarkMode($settingsRoot, [bool]$On) {
    $dark = Find-ByAutomationId $settingsRoot 'DarkBox'
    Assert-True ($null -ne $dark) '找到 DarkBox'
    $p = $dark.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $state = $p.Current.ToggleState
    if ($On -and $state -ne [System.Windows.Automation.ToggleState]::On) { $p.Toggle() }
    elseif (-not $On -and $state -eq [System.Windows.Automation.ToggleState]::On) { $p.Toggle() }
}

function Read-TestSettings([string]$path) {
    return (Get-Content -Raw -LiteralPath $path -Encoding UTF8 | ConvertFrom-Json)
}

$exePath = (Resolve-Path -LiteralPath $Exe).Path
$exeDir = Split-Path -Parent $exePath
$parent = Join-Path $PSScriptRoot 'DMaster.SmokeTest\bin\Release\net10.0'
$work = Join-Path $parent 'uismoke'
$app = Join-Path $work 'app'
if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }

New-Item -ItemType Directory -Force -Path (Join-Path $app 'data'), (Join-Path $app 'downloads') | Out-Null
Copy-Item -LiteralPath $exePath -Destination (Join-Path $app 'DMaster.exe') -Force
$loader = Join-Path $exeDir 'WebView2Loader.dll'
if (Test-Path -LiteralPath $loader) { Copy-Item -LiteralPath $loader -Destination $app -Force }
$exeCopy = Join-Path $app 'DMaster.exe'
$dl = Join-Path $app 'downloads'

$cfg = [ordered]@{
    ShowTrayIcon = $false; AutoResumeOnStartup = $false; ClipboardMode = 0; UpdateAutoCheck = $false
    BrowserTakeover = $false; MediaSniff = $false; CloseToTray = $true; DefaultFolder = $dl; TempFolder = ''
    StartWithWindows = $false; NotifyOnComplete = $false; NotifySound = $false; NotifyFailPopup = $false
    NotifyFailSound = $false; Ed2kEnabled = $false; ConfirmQuickAdd = $false; ConfirmBulkAdd = $false; Theme = 'light'
}
$settingsPath = Join-Path $app 'data\settings.json'
[IO.File]::WriteAllText($settingsPath, ($cfg | ConvertTo-Json), (New-Object Text.UTF8Encoding($false)))

# 隔离假任务：仅用于检查新任务表能否正确显示多行/不同状态；不联网。
$names = @('ubuntu-24.04.2-desktop-amd64.iso', 'Archive_2026_Q4.zip', 'Ocean_Documentary_S01E04.mp4', 'Whispers.in.the.Woods.2024.1080p.mkv', 'Sample_Linux_ISO_2026.iso')
foreach ($n in $names) { [IO.File]::WriteAllText((Join-Path $dl $n), 'DMaster UI smoke dummy file') }
$now = (Get-Date).ToString('o')
$tasks = @(
    @{ Id = 'smoke-1'; Url = 'https://releases.example.invalid/ubuntu-24.04.2-desktop-amd64.iso'; TargetFolder = $dl; Threads = 16; Mode = 0; Kind = 0; State = 4; TotalBytes = 6200000000; DownloadedBytes = 6200000000; FilePath = (Join-Path $dl $names[0]); SpeedLimitKB = 0; CreatedAt = $now },
    @{ Id = 'smoke-2'; Url = 'https://archive.example.invalid/Archive_2026_Q4.zip'; TargetFolder = $dl; Threads = 8; Mode = 0; Kind = 0; State = 4; TotalBytes = 1240000000; DownloadedBytes = 1240000000; FilePath = (Join-Path $dl $names[1]); SpeedLimitKB = 0; CreatedAt = $now },
    @{ Id = 'smoke-3'; Url = 'https://stream.example.invalid/Ocean_Documentary_S01E04.mp4'; TargetFolder = $dl; Threads = 6; Mode = 1; Kind = 0; State = 5; TotalBytes = 838860800; DownloadedBytes = 301989888; Error = '403 Forbidden'; FilePath = (Join-Path $dl $names[2]); SpeedLimitKB = 0; CreatedAt = $now },
    @{ Id = 'smoke-4'; Url = 'https://mirror.example.invalid/sample-whispers-2024-1080p.mkv'; TargetFolder = $dl; Threads = 8; Mode = 1; Kind = 0; State = 3; TotalBytes = 2684354560; DownloadedBytes = 1691143373; FilePath = (Join-Path $dl $names[3]); SpeedLimitKB = 0; CreatedAt = $now },
    @{ Id = 'smoke-5'; Url = 'magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567'; TargetFolder = $dl; Threads = 8; Mode = 0; Kind = 1; State = 3; TotalBytes = 4600000000; DownloadedBytes = 1900000000; Magnet = 'magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567'; InfoHash = '0123456789abcdef0123456789abcdef01234567'; FilePath = (Join-Path $dl $names[4]); SpeedLimitKB = 0; CreatedAt = $now }
)
[IO.File]::WriteAllText((Join-Path $app 'data\tasks.json'), ($tasks | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding($false)))

$proc = $null
$exitCode = 1
try {
    & cmd /c start "" /d "$app" "$exeCopy"
    $deadline = (Get-Date).AddSeconds(20)
    do {
        Start-Sleep -Milliseconds 300
        $proc = Get-ProcessCopy $exeCopy | Select-Object -First 1
    } while ((-not $proc -or $proc.MainWindowHandle -eq [IntPtr]::Zero) -and (Get-Date) -lt $deadline)
    Assert-True ($null -ne $proc -and $proc.MainWindowHandle -ne [IntPtr]::Zero) '隔离 DMaster 启动并出现主窗口'
    Start-Sleep -Milliseconds 1200
    Assert-True ($proc.Responding) '主窗口 Responding'

    $mainHwnd = $proc.MainWindowHandle
    $main = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
    Assert-True ($main.Current.Name -eq 'DMaster 下载器') '主窗标题为「DMaster 下载器」'
    Assert-True ($main.Current.BoundingRectangle.Width -eq 1360 -and $main.Current.BoundingRectangle.Height -eq 840) '默认主窗尺寸 1360×840'

    foreach ($id in @('NewBtn','TorrentBtn','StartBtn','PauseBtn','RemoveBtn','OpenFolderBtn','StartAllBtn','PauseAllBtn','MediaBtn','SettingsBtn','SearchBox','SearchHint','FilterList','TaskGrid','StatusText','DiskUsageText','CaptureText','TotalSpeedText','SummaryText','SidebarSpeed','SidebarSpeedUnit')) {
        Assert-True ($null -ne (Find-ByAutomationId $main $id)) "主窗控件存在：$id"
    }
    $rows = @()
    foreach ($e in (Get-All $main)) { try { if ($e.Current.ControlType.ProgrammaticName -eq 'ControlType.DataItem') { $rows += $e } } catch {} }
    Assert-True ($rows.Count -eq 5) "任务表显示 5 行（实际 $($rows.Count)）"
    foreach ($n in $names) { Assert-True (@($rows | Where-Object { $_.Current.Name -like "$n*" }).Count -eq 1) "任务行可见：$n" }
    $firstRowTexts = @()
    foreach ($e in (Get-All ($rows | Where-Object { $_.Current.Name -like ($names[0] + '*') } | Select-Object -First 1))) {
        try { if ($e.Current.Name) { $firstRowTexts += $e.Current.Name } } catch {}
    }
    Assert-True (@($firstRowTexts | Where-Object { $_ -like '*线程*' }).Count -ge 1) '任务副标题保留线程元数据'
    Assert-True (@($firstRowTexts | Where-Object { $_ -match 'GB|MB|KB' }).Count -ge 1) '任务副标题保留大小元数据'
    $failedRow = $rows | Where-Object { $_.Current.Name -like ($names[2] + '*') } | Select-Object -First 1
    $failedTexts = @()
    foreach ($e in (Get-All $failedRow)) { try { if ($e.Current.Name) { $failedTexts += $e.Current.Name } } catch {} }
    Assert-True (@($failedTexts | Where-Object { $_ -like '*403 Forbidden*' }).Count -ge 1) '失败任务副标题保留错误原因'
    $grid = Find-ByAutomationId $main 'TaskGrid'
    $selection = $grid.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
    $startBefore = (Find-ByAutomationId $main 'StartBtn').Current.IsEnabled
    Assert-True ($startBefore -eq ($selection.Count -gt 0)) '「开始」启用状态与任务表选中状态一致'

    $first = $rows | Where-Object { $_.Current.Name -like ($names[0] + '*') } | Select-Object -First 1
    $first.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 500
    Assert-True ((Find-ByAutomationId $main 'StartBtn').Current.IsEnabled -eq $true) '选中任务后「开始」启用'
    Assert-True ((Find-ByAutomationId $main 'RemoveBtn').Current.IsEnabled -eq $true) '选中任务后「删除」启用'

    # 搜索 / 状态筛选：用真实 UIA 输入校验错误行被筛出与恢复
    $search = Find-ByAutomationId $main 'SearchBox'
    $search.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('Ocean')
    Start-Sleep -Milliseconds 600
    $main = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
    $filteredRows = @()
    foreach ($e in (Get-All $main)) { try { if ($e.Current.ControlType.ProgrammaticName -eq 'ControlType.DataItem') { $filteredRows += $e } } catch {} }
    Assert-True ($filteredRows.Count -eq 1 -and $filteredRows[0].Current.Name -like 'Ocean*') '搜索 Ocean 只保留对应任务行'
    $search = Find-ByAutomationId $main 'SearchBox'
    $search.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('')
    Start-Sleep -Milliseconds 600
    $main = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
    $restoredRows = @()
    foreach ($e in (Get-All $main)) { try { if ($e.Current.ControlType.ProgrammaticName -eq 'ControlType.DataItem') { $restoredRows += $e } } catch {} }
    Assert-True ($restoredRows.Count -eq 5) '清空搜索后恢复 5 行任务'
    $search = Find-ByAutomationId $main 'SearchBox'
    $search.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('zzzz-no-match')
    Start-Sleep -Milliseconds 600
    $main = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
    $noMatchTexts = @()
    foreach ($e in (Get-All $main)) { try { if ($e.Current.Name) { $noMatchTexts += $e.Current.Name } } catch {} }
    Assert-True (@($noMatchTexts | Where-Object { $_ -eq '没有匹配的任务' }).Count -eq 1) '无匹配搜索时显示空状态标题'
    Assert-True (@($noMatchTexts | Where-Object { $_ -like '*左侧筛选改回*' }).Count -eq 1) '无匹配提示文案指向左侧筛选（新布局）'
    $search = Find-ByAutomationId $main 'SearchBox'
    $search.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('')
    Start-Sleep -Milliseconds 600
    $main = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
    $filterList = Find-ByAutomationId $main 'FilterList'
    foreach ($e in (Get-All $filterList)) {
        try {
            if ($e.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem' -and $e.Current.Name -eq '失败') {
                $e.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            }
        } catch {}
    }
    Start-Sleep -Milliseconds 600
    $main = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
    $failedOnly = @()
    foreach ($e in (Get-All $main)) { try { if ($e.Current.ControlType.ProgrammaticName -eq 'ControlType.DataItem') { $failedOnly += $e } } catch {} }
    Assert-True ($failedOnly.Count -eq 1 -and $failedOnly[0].Current.Name -like ($names[2] + '*')) '侧栏「失败」筛选只保留失败任务'
    $filterList = Find-ByAutomationId $main 'FilterList'
    foreach ($e in (Get-All $filterList)) {
        try {
            if ($e.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem' -and $e.Current.Name -eq '全部') {
                $e.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            }
        } catch {}
    }
    Start-Sleep -Milliseconds 600

    # BT 任务选中后打开对等连接抽屉；切回普通任务后收起
    $main = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
    $torrentRow = $null
    foreach ($e in (Get-All $main)) {
        try { if ($e.Current.ControlType.ProgrammaticName -eq 'ControlType.DataItem' -and $e.Current.Name -like ($names[4] + '*')) { $torrentRow = $e } } catch {}
    }
    Assert-True ($null -ne $torrentRow) '找到 BT 任务行'
    $torrentRow.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 900
    $main = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
    $peerTexts = @()
    foreach ($e in (Get-All $main)) { try { if ($e.Current.Name) { $peerTexts += $e.Current.Name } } catch {} }
    Assert-True (@($peerTexts | Where-Object { $_ -like '*当前没有连接*' }).Count -ge 1) '选中 BT 任务后显示对等连接抽屉（空连接态）'
    $firstRow = $null
    foreach ($e in (Get-All $main)) {
        try { if ($e.Current.ControlType.ProgrammaticName -eq 'ControlType.DataItem' -and $e.Current.Name -like ($names[0] + '*')) { $firstRow = $e } } catch {}
    }
    $firstRow.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 700
    $main = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
    $afterPeer = @()
    foreach ($e in (Get-All $main)) { try { if ($e.Current.Name) { $afterPeer += $e.Current.Name } } catch {} }
    Assert-True (@($afterPeer | Where-Object { $_ -like '*当前没有连接*' }).Count -eq 0) '切回普通任务后对等连接抽屉收起'

    # ---------- 三种宽度：无可见控件越界 ----------
    foreach ($sz in @(@(1000,680), @(1180,680), @(1440,900), @(1360,840))) {
        [void][DMUiNative]::MoveWindow($mainHwnd, 80, 60, $sz[0], $sz[1], $true)
        Start-Sleep -Milliseconds 800
        $main = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
        $br = $main.Current.BoundingRectangle
        Assert-True ($br.Width -eq $sz[0] -and $br.Height -eq $sz[1]) "窗口调整到 $($sz[0])×$($sz[1])"
        foreach ($id in @('NewBtn','TorrentBtn','SettingsBtn','SearchBox','StartAllBtn','TaskGrid')) {
            $el = Find-ByAutomationId $main $id
            Assert-True ($null -ne $el -and -not $el.Current.IsOffscreen -and $el.Current.BoundingRectangle.Right -le $br.Right + 1) "$($sz[0]) 宽：$id 在窗口内可见"
        }
        Assert-ControlsInsideWindow $main "$($sz[0])×$($sz[1])"
        if ($sz[0] -lt 1120) {
            $sum = Find-ByAutomationId $main 'SummaryText'
            Assert-True ($null -eq $sum -or $sum.Current.IsOffscreen) '紧凑宽度下摘要块隐藏，标题/搜索让位'
        }
    }

    # ---------- 设置页 + 深色保存 + 切回浅色 ----------
    $settingsBtn = Find-ByAutomationId $main 'SettingsBtn'
    Invoke-Element $settingsBtn
    $sw = Get-VisibleWindowInfo $proc.Id '设置'
    Assert-True ($null -ne $sw) '点击设置打开「设置」窗口'
    $sh = [IntPtr][int64]$sw[0]
    $settings = [System.Windows.Automation.AutomationElement]::FromHandle($sh)
    foreach ($id in @('FolderBox','TempFolderBox','Ok','CancelBtn','NavList')) {
        Assert-True ($null -ne (Find-ByAutomationId $settings $id)) "设置页控件存在：$id"
    }
    $nav = @()
    foreach ($e in (Get-All $settings)) { try { if ($e.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem') { $nav += $e.Current.Name } } catch {} }
    Assert-True ($nav.Count -ge 10) "设置页至少 10 个导航项（实际 $($nav.Count)）"
    foreach ($navName in @('下载','外观与通知','启动与后台','浏览器集成','网络代理','文件处理','BitTorrent','定时下载','快捷键','关于')) {
        Select-NavItem $settings $navName
        Start-Sleep -Milliseconds 350
        $settings = [System.Windows.Automation.AutomationElement]::FromHandle($sh)
        # 设置页内容在 ScrollViewer 中可纵向滚动，只要求所有可见控件不横向越界（纵向在滚动区内可达）
        Assert-ControlsInsideWindow $settings "设置页 $navName" -HorizontalOnly
    }
    Assert-True $true '设置页 10 个分页均可切换，控件不横向越界'
    Select-NavItem $settings '快捷键'
    Start-Sleep -Milliseconds 450
    $settings = [System.Windows.Automation.AutomationElement]::FromHandle($sh)
    foreach ($id in @('HotkeyShowBox','HotkeyPauseBox','HotkeyNewBox','ResetHotkeysBtn')) {
        Assert-True ($null -ne (Find-ByAutomationId $settings $id)) "快捷键页控件存在：$id"
    }
    Assert-True ((Get-TextBoxValue $settings 'HotkeyShowBox') -eq 'Ctrl+Alt+D') '默认「显示主窗口」快捷键显示为 Ctrl+Alt+D'
    Assert-True ((Get-TextBoxValue $settings 'HotkeyPauseBox') -eq 'Ctrl+Alt+S') '默认「暂停全部任务」快捷键显示为 Ctrl+Alt+S'
    Assert-True ((Get-TextBoxValue $settings 'HotkeyNewBox') -eq 'Ctrl+Alt+N') '默认「新建下载任务」快捷键显示为 Ctrl+Alt+N'

    # ---------- 关于页：版本/构建信息、更新区迁移、链接与诊断、许可证折叠 ----------
    Select-NavItem $settings '关于'
    Start-Sleep -Milliseconds 500
    $settings = [System.Windows.Automation.AutomationElement]::FromHandle($sh)
    Assert-True ((Get-TextBoxValue $settings 'AboutVersionText') -match '1\.50\.0') '关于页版本号含 1.50.0'
    $buildLine = Get-TextBoxValue $settings 'AboutBuildLine'
    Assert-True ($buildLine -match '提交' -and $buildLine -match '\.NET' -and $buildLine -match 'Windows') '关于页显示提交/架构/.NET/Windows 构建信息'
    Assert-True ($buildLine -match '(便携版|安装版)') '关于页构建信息标出运行形态（安装版/便携版）'
    foreach ($id in @('UpdateVersionText','UpdateAutoBox','UpdateFeedBox','UpdateCheckBtn','DataDirBox','OpenDataDirBtn','LinkGitHubBtn','LinkReleasesBtn','LinkIssuesBtn','LinkReadmeBtn','DiagSummaryBox','OpenDiagLogBtn','CopyDiagBtn','CopyDiagStatus','NoticesToggleBtn','MitLicenseToggleBtn')) {
        Assert-True ($null -ne (Find-ByAutomationId $settings $id)) "关于页控件存在：$id"
    }
    Assert-True ((Get-TextBoxValue $settings 'UpdateVersionText') -match '1\.50\.0') '软件更新区随版本信息一同位于关于页（1.50.0）'
    $diagText = Get-TextBoxValue $settings 'DiagSummaryBox'
    Assert-True ($diagText -match 'Version:' -and $diagText -match 'Commit:' -and $diagText -match 'InformationalVersion:' -and $diagText -match 'InstalledOrPortable:' -and $diagText -match 'DataDir:' -and $diagText -match 'TaskTotal:' -and $diagText -match 'TaskRunning:' -and $diagText -match 'TaskQueued:' -and $diagText -match 'Theme:') '诊断摘要包含版本/形态/主题/路径/任务计数'
    Assert-True ($diagText -match 'Windows:' -and $diagText -match 'OSArchitecture:' -and $diagText -match 'ProcessArchitecture:' -and $diagText -match '\.NET Runtime:') '诊断摘要包含 Windows/.NET 与架构信息'
    Assert-True ($diagText -notmatch '(?i)https?://' -and $diagText -notmatch '(?i)cookie\s*[:=]' -and $diagText -notmatch '(?i)password\s*[:=]') '诊断摘要不含链接、Cookie 或密码'
    Assert-True ((Find-ByAutomationId $settings 'CopyDiagStatus').Current.Name -match '尚未复制') '诊断复制状态初始为尚未复制'

    # 「启动与后台」只保留启动/托盘：更新区与数据目录已迁到关于页（本页不再显示）
    Select-NavItem $settings '启动与后台'
    Start-Sleep -Milliseconds 450
    $settings = [System.Windows.Automation.AutomationElement]::FromHandle($sh)
    foreach ($id in @('AutoStartBox','ShowTrayBox','TrayBox')) {
        Assert-True ($null -ne (Find-ByAutomationId $settings $id)) "启动页仍保留控件：$id"
    }
    foreach ($id in @('UpdateCheckBtn','UpdateVersionText','DataDirBox')) {
        $moved = Find-ByAutomationId $settings $id
        Assert-True ($null -eq $moved -or $moved.Current.IsOffscreen) "「$id」已迁出启动页（启动页不再显示）"
    }

    # 回到关于页：滚到底部，验证致谢默认收起 → 展开可见 → 再次收起（不加载网页、不打开浏览器）
    Select-NavItem $settings '关于'
    Start-Sleep -Milliseconds 500
    $settings = [System.Windows.Automation.AutomationElement]::FromHandle($sh)
    [void](Scroll-PageToBottom $settings 'PageAbout')
    Start-Sleep -Milliseconds 450
    $settings = [System.Windows.Automation.AutomationElement]::FromHandle($sh)
    Assert-True ($null -eq (Find-ByAutomationId $settings 'NoticesContent')) '关于页默认收起完整第三方致谢'
    $noticesBtn = Find-ByAutomationId $settings 'NoticesToggleBtn'
    Assert-True ($null -ne $noticesBtn -and $noticesBtn.Current.Name -like '*查看完整第三方致谢*') '找到第三方致谢展开按钮'
    Invoke-Element $noticesBtn
    Start-Sleep -Milliseconds 500
    $settings = [System.Windows.Automation.AutomationElement]::FromHandle($sh)
    $noticesBtn = Find-ByAutomationId $settings 'NoticesToggleBtn'
    Assert-True ($null -ne $noticesBtn -and $noticesBtn.Current.Name -like '*收起第三方致谢*') '点击后第三方致谢按钮切换为收起'
    [void](Scroll-PageToBottom $settings 'PageAbout')
    Start-Sleep -Milliseconds 450
    $settings = [System.Windows.Automation.AutomationElement]::FromHandle($sh)
    $notices = Find-ByAutomationId $settings 'NoticesContent'
    Assert-True ($null -ne $notices -and -not $notices.Current.IsOffscreen -and $notices.Current.Name -like '*MonoTorrent*') '展开后完整第三方致谢可见且含 MonoTorrent'
    $noticesBtn = Find-ByAutomationId $settings 'NoticesToggleBtn'
    Invoke-Element $noticesBtn
    Start-Sleep -Milliseconds 500
    $settings = [System.Windows.Automation.AutomationElement]::FromHandle($sh)
    $noticesBtn = Find-ByAutomationId $settings 'NoticesToggleBtn'
    Assert-True ($null -ne $noticesBtn -and $noticesBtn.Current.Name -like '*查看完整第三方致谢*') '再次点击后第三方致谢收起'
    Assert-True ($null -eq (Find-ByAutomationId $settings 'NoticesContent')) '收起后第三方致谢内容不再显示'

    # MIT 许可证同样默认收起，展开后可见完整 MIT 文本，再次点击收起
    [void](Scroll-PageToBottom $settings 'PageAbout')
    Start-Sleep -Milliseconds 350
    $settings = [System.Windows.Automation.AutomationElement]::FromHandle($sh)
    Assert-True ($null -eq (Find-ByAutomationId $settings 'MitLicenseContent')) '关于页默认收起 MIT 许可证'
    $mitBtn = Find-ByAutomationId $settings 'MitLicenseToggleBtn'
    Invoke-Element $mitBtn
    Start-Sleep -Milliseconds 500
    $settings = [System.Windows.Automation.AutomationElement]::FromHandle($sh)
    [void](Scroll-PageToBottom $settings 'PageAbout')
    Start-Sleep -Milliseconds 450
    $settings = [System.Windows.Automation.AutomationElement]::FromHandle($sh)
    $mit = Find-ByAutomationId $settings 'MitLicenseContent'
    Assert-True ($null -ne $mit -and -not $mit.Current.IsOffscreen -and $mit.Current.Name -like '*Permission is hereby granted*' -and $mit.Current.Name -like '*Copyright (c) 2026 FunnyGold*') '展开后完整 MIT 许可证可见'
    $mitBtn = Find-ByAutomationId $settings 'MitLicenseToggleBtn'
    Assert-True ($null -ne $mitBtn -and $mitBtn.Current.Name -like '*收起 MIT 许可证*') 'MIT 许可证按钮切换为收起'
    Invoke-Element $mitBtn
    Start-Sleep -Milliseconds 500
    $settings = [System.Windows.Automation.AutomationElement]::FromHandle($sh)
    Assert-True ($null -eq (Find-ByAutomationId $settings 'MitLicenseContent')) '再次点击后 MIT 许可证收起'

    Select-NavItem $settings '外观与通知'
    Start-Sleep -Milliseconds 500
    $dark = Find-ByAutomationId $settings 'DarkBox'
    Assert-True ($null -ne $dark) '切换导航后找到 DarkBox'
    Assert-True ($dark.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq [System.Windows.Automation.ToggleState]::Off) '初始为浅色主题'
    Toggle-DarkMode $settings $true
    Start-Sleep -Milliseconds 800
    Assert-True ((Read-TestSettings $settingsPath).Theme -eq 'light') '切换深色预览但未保存时 settings.json 仍为 light'
    Invoke-Element (Find-ByAutomationId $settings 'Ok')
    Start-Sleep -Seconds 1
    Assert-True ((Read-TestSettings $settingsPath).Theme -eq 'dark') '保存后 settings.json 主题为 dark'
    Assert-True (-not $proc.HasExited) '保存设置后主窗仍存活'

    # 再次打开设置，关闭深色并保存回浅色
    $main = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
    Invoke-Element (Find-ByAutomationId $main 'SettingsBtn')
    $sw = Get-VisibleWindowInfo $proc.Id '设置'
    Assert-True ($null -ne $sw) '再次打开设置窗口'
    $settings = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr][int64]$sw[0])
    Select-NavItem $settings '外观与通知'
    Start-Sleep -Milliseconds 500
    Toggle-DarkMode $settings $false
    Start-Sleep -Milliseconds 800
    Invoke-Element (Find-ByAutomationId $settings 'Ok')
    Start-Sleep -Seconds 1
    Assert-True ((Read-TestSettings $settingsPath).Theme -eq 'light') '再次保存后主题恢复 light'
    Assert-True (-not $proc.HasExited) '主题热切换两轮后主窗仍存活'

    # 媒体嗅探窗口（非模态）能打开、可找到并正常关闭
    $main = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
    Invoke-Element (Find-ByAutomationId $main 'MediaBtn')
    $mw = Get-VisibleWindowInfo $proc.Id '媒体嗅探'
    Assert-True ($null -ne $mw) '点击媒体嗅探打开「媒体嗅探」窗口'
    if ($null -ne $mw) {
        $mediaRoot = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr][int64]$mw[0])
        Assert-True ($mediaRoot.Current.Name -eq '媒体嗅探') '媒体嗅探窗口标题正确'
        $mediaRoot.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
        Start-Sleep -Milliseconds 800
        Assert-True ($null -eq (Get-VisibleWindowInfo $proc.Id '媒体嗅探')) '媒体嗅探窗口关闭后不再可见'
    }

    # 模态对话框：后台线程 Invoke 会阻塞直到关窗，这里用独立 PowerShell job 打开，主线程发现/关窗
    foreach ($pair in @(@('NewBtn','新建下载任务'), @('TorrentBtn','BT 下载'))) {
        $dlgTitle = $pair[1]
        $job = Start-Job -ArgumentList $proc.Id, $pair[0] -ScriptBlock {
            param($targetPid, $buttonId)
            Add-Type -AssemblyName UIAutomationClient
            Add-Type -AssemblyName UIAutomationTypes
            $p = Get-Process -Id $targetPid
            $root = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
            $btn = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
                (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $buttonId)))
            if ($null -eq $btn) { throw "找不到按钮 $buttonId" }
            $btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        }
        $dlgWin = Get-VisibleWindowInfo $proc.Id $dlgTitle
        Assert-True ($null -ne $dlgWin) "点击 $($pair[0]) 打开「$dlgTitle」窗口"
        if ($null -ne $dlgWin) {
            $dlgRoot = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr][int64]$dlgWin[0])
            Assert-True ($dlgRoot.Current.Name -eq $dlgTitle) "模态窗标题正确：$dlgTitle"
            $dlgRoot.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
            Start-Sleep -Milliseconds 600
            [void](Wait-Job $job -Timeout 5)
            Assert-True ($job.State -eq 'Completed') "模态窗「$dlgTitle」关闭后调用返回"
        }
        Remove-Job $job -Force -ErrorAction SilentlyContinue
    }

    $diag = Join-Path $app 'data\diag.log'
    if (Test-Path -LiteralPath $diag) {
        $bad = @(Select-String -LiteralPath $diag -Pattern '未处理异常' -Encoding UTF8)
        Assert-True ($bad.Count -eq 0) 'diag.log 无未处理异常'
    }
    Write-Host ""
    Write-Host "UI SMOKE PASSED: $script:pass assertions" -ForegroundColor Green
    $exitCode = 0
}
finally {
    $mine = Get-ProcessCopy $exeCopy
    if ($mine) { $mine | Stop-Process -Force -ErrorAction SilentlyContinue; Start-Sleep -Milliseconds 500 }
    if (-not $Keep -and (Test-Path -LiteralPath $work)) {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    } else {
        Write-Host "保留隔离副本：$work"
    }
}
exit $exitCode
