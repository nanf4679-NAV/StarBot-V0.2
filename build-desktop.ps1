param(
    [string]$Output = (Join-Path $PSScriptRoot 'dist'),
    [string]$Build = (Join-Path $PSScriptRoot 'build')
)

$ErrorActionPreference = 'Stop'
$project = $PSScriptRoot
$wpfDir = Join-Path $project 'windows_native'
$embeddedDir = Join-Path $wpfDir 'EmbeddedEngine'
New-Item -ItemType Directory -Path $embeddedDir -Force | Out-Null
New-Item -ItemType Directory -Path $Output -Force | Out-Null

Write-Host "1/2 Building headless native Python backend (agy-engine.exe)..."
python -m PyInstaller --noconfirm --clean --onefile --console --name agy-engine `
    --distpath $embeddedDir --workpath $Build --specpath $Build `
    --icon (Join-Path $project 'assets\icon.ico') `
    --add-data "$(Join-Path $project 'roles.json');." `
    --add-data "$(Join-Path $project 'web');web" `
    (Join-Path $project 'native_engine.py')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "2/2 Publishing .NET 8 WPF Native Client (StarBot.exe)..."
$pubDir = Join-Path $Build 'wpf-publish'
dotnet publish (Join-Path $wpfDir 'AgyWorkbench.csproj') `
    -c Release -r win-x64 --self-contained true `
    -p:Version=0.2.0 -p:DebugType=None -p:DebugSymbols=false `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $pubDir --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$artifact = Join-Path $Output 'StarBot-v0.2.0-win-x64-standalone.exe'
Copy-Item -LiteralPath (Join-Path $pubDir 'StarBot.exe') -Destination $artifact -Force
Write-Host "Built standalone Windows app -> $artifact"
