<#
.SYNOPSIS
    从已经构建的 Windows 独立版生成当前用户安装向导。
.EXAMPLE
    .\build-installer.ps1 -StandalonePath .\dist\星穹小伴.exe
#>
[CmdletBinding()]
param(
    [string]$Version = '',
    [string]$OutDir = (Join-Path $PSScriptRoot 'dist'),
    [string]$StandalonePath = ''
)

$ErrorActionPreference = 'Stop'
$OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
$versionPattern = '^(?<number>[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?)(?:-[A-Za-z0-9][A-Za-z0-9.-]*)?\z'
if ($Version -and $Version -notmatch $versionPattern) { throw '版本号格式无效。' }

if (-not $StandalonePath) {
    $candidates = @()
    if ($Version) {
        $name = "StarBot-v$Version-win-x64-standalone.exe"
        $candidates += Join-Path $OutDir $name
        $candidates += Join-Path $PSScriptRoot "dist\$name"
    }
    $candidates += Join-Path $OutDir '星穹小伴.exe'
    $StandalonePath = $candidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
}
if (-not $StandalonePath -or -not (Test-Path -LiteralPath $StandalonePath -PathType Leaf)) {
    throw '请先构建独立版，或使用 -StandalonePath 指定主程序。'
}
$exe = Get-Item -LiteralPath $StandalonePath
$info = $exe.VersionInfo
$productVersion = ($info.ProductVersion -split '\+')[0]
if ($exe.Extension -ne '.exe' -or $info.InternalName -ne 'StarBot.dll' -or $productVersion -notmatch $versionPattern) {
    throw '输入文件不是带版本信息的 StarBot Windows 独立版。'
}
$numericVersion = $Matches.number
if ($Version -and $Version -cne $productVersion) {
    throw "指定版本 $Version 与主程序版本 $productVersion 不一致。"
}
$Version = $productVersion
if ($exe.Name -match '^StarBot-v(.+)-win-x64-standalone\.exe$' -and $Matches[1] -cne $Version) {
    throw '独立版文件名与主程序版本不一致。'
}
$resourceVersion = $numericVersion
if ($resourceVersion.Split('.').Length -eq 3) { $resourceVersion += '.0' }
$fileVersion = @($info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart) -join '.'
if ($fileVersion -ne $resourceVersion) { throw '主程序的文件版本与产品版本不一致。' }

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc -PathType Leaf)) { throw "找不到 Windows .NET Framework 编译器 $csc" }
$outSetup = Join-Path $OutDir "StarBot-星穹小伴-v$Version-安装包.exe"
if (Test-Path -LiteralPath $outSetup) { throw '同版本安装包已存在，请指定新的 -OutDir。' }

# Package only the blank, public proxy template. Never look for a private .env.
$example = Join-Path $PSScriptRoot 'docs\sandbox.env.example'
$settings = @(Get-Content -LiteralPath $example -Encoding UTF8 | Where-Object { $_ -notmatch '^\s*(#.*)?$' })
if ($settings.Count -ne 1 -or $settings[0] -cne 'SANDBOX_PROXY_URL=') {
    throw '代理模板只能包含注释和留空的 SANDBOX_PROXY_URL。'
}

$quickGuide = @"
星穹小伴 v$Version

打开星穹小伴，先为助手选择本机工具或模型服务。首次发消息并收到回复后即可确认连接。
预览网页代码和语音工作室需要 Microsoft Edge WebView2 运行时。

和朋友聊天
1. 在「P2P 加密群」打开「配对码」。房主生成匹配码，把匹配码和一次性 PIN 分开告知朋友。
2. 朋友填入两项信息后申请加入。房主核对设备指纹，确认是本人后再点「允许并信任」。
3. 可以拖入文件或粘贴图片。打开「仅人类可见」后，消息和附件不加入 AI 对话上下文。

共享本机工具
在「沙箱与共享」中只开启需要的工具。共享可能消耗你的服务额度。
如需 Docker 模式，请阅读 docs\P2P_CHAT.md，其中说明了认证目录、代理和镜像的配置。

卸载
先退出星穹小伴，再打开安装目录里的「卸载星穹小伴.exe」。个人会话和已修改的文件会保留。
"@

$icon = Join-Path $PSScriptRoot 'assets\icon.ico'
$source = Join-Path $PSScriptRoot 'installer\StarBotSetup.cs'
[xml]$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'installer\app.manifest') -Raw -Encoding UTF8
$manifest.assembly.assemblyIdentity.version = $resourceVersion
$constants = @"
namespace StarBotSetup {
    internal static partial class Program {
        internal const string AppVersion = "$Version";
        internal const string NumericVersion = "$numericVersion";
    }
}
"@

# Do not reuse or clear another build's staging area.
[IO.Directory]::CreateDirectory($OutDir) | Out-Null
$scratch = Join-Path $OutDir ('.installer-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
$versionFile = Join-Path $scratch 'Version.g.cs'
$manifestFile = Join-Path $scratch 'setup.manifest'
$guide = Join-Path $scratch 'guide.txt'
$payload = Join-Path $scratch 'StarBotPayload.zip'
$helper = Join-Path $scratch 'Uninstall.exe'
$setup = Join-Path $scratch 'Setup.exe'
try {
    [IO.File]::WriteAllText($versionFile, $constants, [Text.Encoding]::UTF8)
    [IO.File]::WriteAllText($guide, $quickGuide, [Text.Encoding]::UTF8)
    $manifest.Save($manifestFile)
    $common = @(
        '/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/utf8output', '/codepage:65001',
        "/win32icon:$icon", "/win32manifest:$manifestFile",
        '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
        '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll', '/r:Microsoft.CSharp.dll'
    )
    & $csc @common '/define:UNINSTALL_ONLY' "/out:$helper" $versionFile $source
    if ($LASTEXITCODE -ne 0) { throw '卸载程序编译失败。' }

    $files = [ordered]@{
        '星穹小伴.exe' = $exe.FullName
        '卸载星穹小伴.exe' = $helper
        'Dockerfile.sandbox' = Join-Path $PSScriptRoot 'Dockerfile.sandbox'
        'docs/sandbox.env.example' = $example
        'docs/P2P_CHAT.md' = Join-Path $PSScriptRoot 'docs\P2P_CHAT.md'
        '快速上手指南.txt' = $guide
    }
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::Open($payload, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($item in $files.GetEnumerator()) {
            if (-not $item.Key.EndsWith('.exe')) {
                $text = Get-Content -LiteralPath $item.Value -Raw -Encoding UTF8
                if ($text -match 'sk-[A-Za-z0-9_-]{16,}|AIza[A-Za-z0-9_-]{20,}|[A-Z]:[\\/]Users[\\/][^<\\/\s]|BEGIN [A-Z ]*PRIVATE KEY') {
                    throw "安装内容检查失败，请检查 $($item.Key)。"
                }
            }
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $item.Value, $item.Key) | Out-Null
        }
    } finally { $zip.Dispose() }
    Write-Output "PRIVACY_AUDIT_PASSED ($($files.Count) clean files)"
    & $csc @common "/resource:$payload,StarBotPayload.zip" "/out:$setup" $versionFile $source
    if ($LASTEXITCODE -ne 0) { throw '安装程序编译失败。' }
    $built = (Get-Item -LiteralPath $setup).VersionInfo
    if ($built.ProductVersion -cne $Version -or $built.FileVersion -ne $numericVersion) {
        throw '安装程序版本校验失败。'
    }
    [IO.File]::Move($setup, $outSetup)
    Write-Output "SETUP_BUILT_OK $outSetup"
} finally {
    foreach ($temp in @($guide, $versionFile, $manifestFile, $payload, $helper, $setup)) {
        if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
    }
    [IO.Directory]::Delete($scratch)
}
