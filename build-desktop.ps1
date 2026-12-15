param(
    [string]$Output = (Join-Path $PSScriptRoot 'dist'),
    [string]$Build = (Join-Path $PSScriptRoot 'build'),
    [string]$Version = '0.2.6-preview.4',
    [string]$PythonExe = '',
    [string]$DotnetExe = '',
    [switch]$FrameworkDependent,
    [switch]$NoShortcut
)

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^(?<number>\d+\.\d+\.\d+(?:\.\d+)?)(?:-[A-Za-z0-9][A-Za-z0-9.-]*)?$') {
    throw '版本号格式无效。'
}
$numericVersion = $Matches.number
$project = $PSScriptRoot
$wpfDir = Join-Path $project 'windows_native'
$embeddedDir = Join-Path $wpfDir 'EmbeddedEngine'
New-Item -ItemType Directory -Path $embeddedDir -Force | Out-Null
New-Item -ItemType Directory -Path $Output -Force | Out-Null

function Resolve-PythonExe {
    param([string]$Preferred)
    $candidates = New-Object System.Collections.Generic.List[string]
    if (-not [string]::IsNullOrWhiteSpace($Preferred) -and (Test-Path $Preferred)) {
        $candidates.Add($Preferred)
    }
    foreach ($venvPy in @(
        (Join-Path $project '.venv\Scripts\python.exe'),
        (Join-Path $project 'venv\Scripts\python.exe')
    )) {
        if (Test-Path $venvPy) { $candidates.Add($venvPy) }
    }
    $pyCmd = Get-Command py -ErrorAction SilentlyContinue
    if ($pyCmd) {
        foreach ($ver in @('-3.11', '-3.12', '-3.10', '-3')) {
            try {
                $p = (& py $ver -c "import sys; print(sys.executable)" 2>$null | Select-Object -First 1)
                if ($p -and (Test-Path $p.Trim()) -and -not $candidates.Contains($p.Trim())) {
                    $candidates.Add($p.Trim())
                }
            } catch {}
        }
    }
    foreach ($cmd in (Get-Command python -All -ErrorAction SilentlyContinue)) {
        if ($cmd.Source -and (Test-Path $cmd.Source) -and $cmd.Source -notmatch 'WindowsApps\\python\.exe$' -and -not $candidates.Contains($cmd.Source)) {
            $candidates.Add($cmd.Source)
        }
    }
    if ($candidates.Count -eq 0) {
        throw "未找到可用的 Python 3（请先安装 Python 3.10+ 并勾选 Add to PATH，或通过 -PythonExe 指定绝对路径）。"
    }
    foreach ($py in $candidates) {
        & $py -c "import PyInstaller, cryptography, iroh" 2>$null
        if ($LASTEXITCODE -eq 0) { return $py }
    }
    $chosen = $candidates[0]
    Write-Host "Using Python: $chosen (installing PyInstaller, cryptography and iroh)..."
    & $chosen -m pip install --upgrade pyinstaller cryptography iroh
    if ($LASTEXITCODE -ne 0) {
        throw "自动安装 PyInstaller / cryptography / iroh 失败，请手动执行：$chosen -m pip install pyinstaller cryptography iroh"
    }
    return $chosen
}

function Resolve-DotnetExe {
    param([string]$Preferred)
    $candidates = @(
        $Preferred,
        (Join-Path $project '.dotnet\dotnet.exe'),
        (Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'),
        'C:\Program Files\dotnet\dotnet.exe'
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }

    $pathDotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($pathDotnet -and $pathDotnet.Source) {
        $candidates = @($pathDotnet.Source) + $candidates
    }
    foreach ($dn in $candidates) {
        if (Test-Path $dn) {
            $sdks = & $dn --list-sdks 2>$null
            if ($sdks -match '^8\.') { return $dn }
        }
    }
    throw @"
未检测到 .NET 8 SDK。你可以选择以下任一方式：
1) 下载绿色免安装 .NET 8 SDK 解压到 $project\.dotnet\ 目录后重试；
2) 或运行：winget install Microsoft.DotNet.SDK.8
"@
}

$pyExe = Resolve-PythonExe -Preferred $PythonExe
$dnExe = Resolve-DotnetExe -Preferred $DotnetExe
$selfContainedFlag = if ($FrameworkDependent) { 'false' } else { 'true' }
Write-Host "Python : $pyExe"
Write-Host ".NET 8 : $dnExe (self-contained=$selfContainedFlag)"

Write-Host "1/3 Building headless native Python backend (agy-engine.exe)..."
& $pyExe -m PyInstaller --noconfirm --clean --onefile --windowed --name agy-engine `
    --distpath $embeddedDir --workpath $Build --specpath $Build `
    --icon (Join-Path $project 'assets\icon.ico') `
    --collect-all iroh `
    --add-data "$(Join-Path $project 'roles.json');." `
    --add-data "$(Join-Path $project 'web');web" `
    (Join-Path $project 'native_engine.py')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "2/3 Publishing .NET 8 WPF Native Client (v$Version)..."
$pubDir = Join-Path $Build 'wpf-publish'
& $dnExe publish (Join-Path $wpfDir 'AgyWorkbench.csproj') `
    -c Release -r win-x64 --self-contained $selfContainedFlag `
    "-p:Version=$Version" "-p:FileVersion=$numericVersion" "-p:AssemblyVersion=$numericVersion" -p:DebugType=None -p:DebugSymbols=false `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $pubDir --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$artifact = Join-Path $Output "StarBot-v$Version-win-x64-standalone.exe"
$zhExe = Join-Path $Output '星穹小伴.exe'
Copy-Item -LiteralPath (Join-Path $pubDir 'StarBot.exe') -Destination $artifact -Force
Copy-Item -LiteralPath (Join-Path $pubDir 'StarBot.exe') -Destination $zhExe -Force
Copy-Item -LiteralPath (Join-Path $embeddedDir 'agy-engine.exe') -Destination (Join-Path $Build 'agy-engine-cached.exe') -Force
Remove-Item -LiteralPath (Join-Path $embeddedDir 'agy-engine.exe') -Force -ErrorAction SilentlyContinue

if (-not $NoShortcut) {
    Write-Host "3/3 Creating Desktop shortcut (星穹小伴)..."
    try {
        $desktop = [Environment]::GetFolderPath('Desktop')
        $lnkPath = Join-Path $desktop '星穹小伴.lnk'
        $wsh = New-Object -ComObject WScript.Shell
        $sc = $wsh.CreateShortcut($lnkPath)
        $sc.TargetPath = $zhExe
        $sc.WorkingDirectory = $Output
        $sc.IconLocation = "$zhExe,0"
        $sc.Description = "StarBot · 星穹小伴 v$Version"
        $sc.Save()
        Write-Host "Desktop shortcut created -> $lnkPath"
    } catch {
        Write-Warning "创建桌面快捷方式失败（不影响 dist 内 exe 正常启动）：$_"
    }
}

Write-Host "Built standalone Windows app -> $artifact"
