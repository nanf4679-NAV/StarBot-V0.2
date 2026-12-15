[CmdletBinding()]
param(
    [ValidateSet('cpu', 'both')]
    [string]$Backend = 'cpu'
)

$ErrorActionPreference = 'Stop'

# Match App.RunWithArgs and LocalInference. A legacy directory alone is not an existing profile.
if ($env:AGY_LOCAL_ENGINE_DIR) {
    $engine = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($env:AGY_LOCAL_ENGINE_DIR)
} else {
    $local = $env:LOCALAPPDATA
    if (-not $local) { $local = [Environment]::GetFolderPath('LocalApplicationData') }
    if (-not $local) { throw '找不到本机应用数据目录，请设置 AGY_LOCAL_ENGINE_DIR。' }
    $legacy = Join-Path $local 'Agy Workbench'
    $profileDir = Join-Path $local 'StarryCompanion'
    if ([IO.File]::Exists((Join-Path $legacy 'workbench.sqlite3')) -and
        -not [IO.File]::Exists((Join-Path $profileDir 'workbench.sqlite3'))) {
        $profileDir = $legacy
    }
    $engine = Join-Path $profileDir 'inference'
}

# A custom model belongs to the user. Only install the runtime in that case.
if ($env:AGY_LOCAL_MODEL_FILE) {
    $customModel = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($env:AGY_LOCAL_MODEL_FILE)
    if (-not [IO.File]::Exists($customModel)) {
        throw 'AGY_LOCAL_MODEL_FILE 指向的模型文件不存在。请修正路径，或清除此变量后再安装默认模型。'
    }
}
$cache = Join-Path $engine 'downloads'
[IO.Directory]::CreateDirectory($cache) | Out-Null

function Get-VerifiedAsset([string[]]$Locations, [string]$Path, [string]$Sha256) {
    if ((Test-Path -LiteralPath $Path) -and (Get-FileHash -LiteralPath $Path).Hash -eq $Sha256) { return }
    $staging = "$Path.part"
    foreach ($location in $Locations) {
        & curl.exe --fail --location --retry 2 --connect-timeout 20 --continue-at - --output $staging $location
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
$targets = @('cpu')
if ($Backend -eq 'both') { $targets += 'vulkan' }
foreach ($target in $targets) {
    $name = "llama-b12900-bin-win-$target-x64.zip"
    $archive = Join-Path $cache $name
    Get-VerifiedAsset @("$release/$name") $archive $binaries[$target]
    $runtime = Join-Path $engine $target
    Expand-Archive -LiteralPath $archive -DestinationPath $runtime -Force
    if (-not [IO.File]::Exists((Join-Path $runtime 'llama-server.exe'))) {
        throw "解压后未找到 $target 运行程序，请检查 $runtime。"
    }
}

if (-not $env:AGY_LOCAL_MODEL_FILE) {
    $model = 'Qwen3-4B-Instruct-2507-Q4_K_M.gguf'
    $repo = 'lmstudio-community/Qwen3-4B-Instruct-2507-GGUF'
    $mirrors = @("https://modelscope.cn/models/$repo/resolve/master/$model", "https://huggingface.co/$repo/resolve/main/$model")
    Get-VerifiedAsset $mirrors (Join-Path $engine 'model.gguf') '8cdb57cbb880d313736a9bc4e3d3d2485f145b5e19cf33783746e753e82641fc'
}
Write-Output "本机模型文件已准备好。运行时目录为 $engine。请重新打开星穹小伴。"
