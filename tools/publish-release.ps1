param(
    [string]$Repo = "FunnyGold/DMaster",
    [string]$Version = "",
    [string]$Notes = ""
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$setupDir = Join-Path $root 'dist\setup'

if ([string]::IsNullOrWhiteSpace($Version)) {
    $csproj = Join-Path $root 'src\DMaster.App\DMaster.App.csproj'
    $Version = ([regex]::Match([IO.File]::ReadAllText($csproj), '<Version>([^<]+)</Version>')).Groups[1].Value
}

if ([string]::IsNullOrWhiteSpace($Version)) { throw '拿不到版本号' }

$setup = Join-Path $setupDir "DMaster-Setup-$Version.exe"
$zip = Join-Path $setupDir "DMaster-$Version-portable.zip"

if (!(Test-Path $setup)) { throw "找不到安装包: $setup（先跑 build 和 ISCC）" }
if (!(Test-Path $zip)) { throw "找不到便携包: $zip" }

# 从 Windows 凭据管理器取 GitHub token（不打印）
$cred = ("protocol=https`nhost=github.com`n`n" | & git credential fill 2>$null)
$token = (($cred -split "`n") | Where-Object { $_ -like 'password=*' }) | ForEach-Object { $_.Substring(9).Trim() } | Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($token)) { throw '没有找到 GitHub 凭据（git credential fill 为空）' }

$headers = @{
    Authorization          = "Bearer $token"
    'User-Agent'           = 'DMaster-Release'
    Accept                 = 'application/vnd.github+json'
}

$tag = "v$Version"
$sha = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
$size = (Get-Item $setup).Length
$url = "https://github.com/$Repo/releases/download/$tag/DMaster-Setup-$Version.exe"

if ([string]::IsNullOrWhiteSpace($Notes)) {
    $Notes = "DMaster $Version"
}

# 更新清单（每个 release 都叫 dmaster-update.json，latest/download 永远指向最新一份）
$manifestPath = Join-Path $setupDir 'dmaster-update.json'
$manifest = [ordered]@{
    version = $Version
    url     = $url
    sha256  = $sha
    size    = $size
    notes   = $Notes
}
[IO.File]::WriteAllText($manifestPath, (($manifest | ConvertTo-Json) -replace "`r?`n", "`n"), (New-Object Text.UTF8Encoding($false)))

# 已存在的 release 就复用，否则新建
$release = $null
try {
    $release = Invoke-RestMethod "https://api.github.com/repos/$Repo/releases/tags/$tag" -Headers $headers -TimeoutSec 60
} catch {
    $body = @{
        tag_name = $tag
        name = "DMaster $Version"
        body = $Notes
        draft = $false
        prerelease = $false
    } | ConvertTo-Json

    # PowerShell 5.1 用字符串当 Body 时会按 Latin-1 发送，中文会变成问号；必须显式转 UTF-8 字节。
    $release = Invoke-RestMethod "https://api.github.com/repos/$Repo/releases" -Method Post -Headers $headers -Body ([Text.Encoding]::UTF8.GetBytes($body)) -ContentType 'application/json; charset=utf-8' -TimeoutSec 120
}

# 已存在的 release：如果说明和这次不一致就更新（同样要 UTF-8 字节，否则中文变问号）
if ($release -and $release.body -ne $Notes) {
    $patch = @{ body = $Notes } | ConvertTo-Json
    try {
        $release = Invoke-RestMethod "https://api.github.com/repos/$Repo/releases/$($release.id)" -Method Patch -Headers $headers -Body ([Text.Encoding]::UTF8.GetBytes($patch)) -ContentType 'application/json; charset=utf-8' -TimeoutSec 60
        "已更新 release 说明"
    } catch {
        "更新 release 说明失败: " + $_.Exception.Message
    }
}

"release: " + $release.html_url + "  id=" + $release.id

# 上传资产（同名已存在就跳过）
$existing = @()
if ($release.assets) { $existing = @($release.assets | ForEach-Object { $_.name }) }

foreach ($item in @(
    @{ Path = $setup; Name = "DMaster-Setup-$Version.exe" },
    @{ Path = $zip; Name = "DMaster-$Version-portable.zip" },
    @{ Path = $manifestPath; Name = 'dmaster-update.json' }
)) {
    if ($existing -contains $item.Name) {
        "跳过已存在: " + $item.Name
        continue
    }

    "上传 " + $item.Name + " (" + [math]::Round((Get-Item $item.Path).Length / 1MB, 1) + " MB)…"

    $upload = "https://uploads.github.com/repos/$Repo/releases/$($release.id)/assets?name=" + $item.Name
    $asset = Invoke-RestMethod $upload -Method Post -Headers $headers -ContentType 'application/octet-stream' -InFile $item.Path -TimeoutSec 1800

    "  完成，state=" + $asset.state + " size=" + $asset.size
}

"清单地址: https://github.com/$Repo/releases/latest/download/dmaster-update.json"
"sha256: $sha"
