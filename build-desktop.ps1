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
python -m PyInstaller --noconfirm --onefile --windowed --name agy-engine `
    --distpath $embeddedDir --workpath $Build --specpath $Build `
    --icon (Join-Path $project 'assets\icon.ico') `
    --add-data "$(Join-Path $project 'roles.json');." `
    --add-data "$(Join-Path $project 'web');web" `
    (Join-Path $project 'native_engine.py')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "2/2 Publishing .NET 8 WPF Native Client (StarBot.exe)..."
$pubDir = Join-Path $Build 'wpf-publish'
dotnet publish (Join-Path $wpfDir 'AgyWorkbench.csproj') `
    -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $pubDir --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Copy-Item (Join-Path $pubDir 'StarBot.exe') (Join-Path $Output 'StarBot.exe') -Force
Copy-Item (Join-Path $pubDir 'StarBot.exe') (Join-Path $Output '星穹小伴.exe') -Force
Copy-Item (Join-Path $embeddedDir 'agy-engine.exe') (Join-Path $Build 'agy-engine-cached.exe') -Force
Remove-Item (Join-Path $embeddedDir 'agy-engine.exe') -Force -ErrorAction SilentlyContinue
Write-Host "Built native Windows app -> $(Join-Path $Output 'StarBot.exe')"
