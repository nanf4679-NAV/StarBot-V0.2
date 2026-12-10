param(
    [ValidateSet('cpu', 'vulkan', 'both')]
    [string]$Backend = 'cpu'
)

$ErrorActionPreference = 'Stop'
$legacy = Join-Path $env:LOCALAPPDATA 'Agy Workbench'
$current = Join-Path $env:LOCALAPPDATA 'StarryCompanion'
# Match the WPF launcher's database-based choice on first run and upgrades.
$profile = $current
if ((Test-Path -LiteralPath (Join-Path $legacy 'workbench.sqlite3')) -and
    !(Test-Path -LiteralPath (Join-Path $current 'workbench.sqlite3'))) { $profile = $legacy }
$engine = if ($env:AGY_LOCAL_ENGINE_DIR) { $env:AGY_LOCAL_ENGINE_DIR } else { Join-Path $profile 'inference' }
$cache = Join-Path $engine 'downloads'
New-Item -ItemType Directory -Force -Path $cache | Out-Null

function Get-VerifiedAsset([string[]]$Locations, [string]$Path, [string]$Sha256) {
    if ((Test-Path -LiteralPath $Path) -and (Get-FileHash -LiteralPath $Path).Hash -eq $Sha256) { return }
    $staging = "$Path.part"
    foreach ($location in $Locations) {
        & curl.exe --fail --location --retry 3 --connect-timeout 20 --output $staging $location
        if ($LASTEXITCODE -eq 0 -and (Get-FileHash -LiteralPath $staging).Hash -eq $Sha256) {
            Move-Item -LiteralPath $staging -Destination $Path -Force
            return
        }
    }
    throw "下载或 SHA-256 校验失败：$Path"
}

$release = 'https://github.com/ggml-org/llama.cpp/releases/download/b12900'
$binaries = @{
    cpu = 'a42bf47b04636cc41a7bde6f3c8da2ce42435d8d8f5403123dc172aaf64316cc'
    vulkan = '7434b12aca65439475cf5c91d7cc48d08c3e4ee13ca804aaab0dc21aae9e4585'
}
$selected = if ($Backend -eq 'both') { @('cpu', 'vulkan') } else { @($Backend) }
foreach ($variant in $selected) {
    $name = "llama-b12900-bin-win-$variant-x64.zip"
    $archive = Join-Path $cache $name
    Get-VerifiedAsset @("$release/$name") $archive $binaries[$variant]
    $target = Join-Path $engine $variant
    Expand-Archive -LiteralPath $archive -DestinationPath $target -Force
    if (!(Test-Path -LiteralPath (Join-Path $target 'llama-server.exe'))) {
        $servers = @(Get-ChildItem -LiteralPath $target -Filter 'llama-server.exe' -Recurse -File)
        if ($servers.Count -ne 1) { throw "压缩包中未找到唯一的 llama-server.exe：$archive" }
        Get-ChildItem -LiteralPath $servers[0].DirectoryName | Copy-Item -Destination $target -Recurse -Force
    }
}

$model = 'Qwen3-4B-Instruct-2507-Q4_K_M.gguf'
$repo = 'lmstudio-community/Qwen3-4B-Instruct-2507-GGUF'
$mirrors = @("https://modelscope.cn/models/$repo/resolve/master/$model", "https://huggingface.co/$repo/resolve/main/$model")
Get-VerifiedAsset $mirrors (Join-Path $engine 'model.gguf') '8cdb57cbb880d313736a9bc4e3d3d2485f145b5e19cf33783746e753e82641fc'
Write-Output '本机模型安装完成。请重新打开星穹小伴（StarBot）。'
