<#
.SYNOPSIS
  Build the whisper-cli that runs on the graphics card (Vulkan: NVIDIA, AMD and Intel)
  into src/MeetingNotes.App/vendor/gpu/, next to the processor-only one.

.DESCRIPTION
  whisper.cpp publishes no Vulkan build for Windows, so we make our own from the same
  source version as setup-whisper.ps1. One self-contained .exe: it needs only
  vulkan-1.dll, which comes with the graphics driver. Without it the program doesn't
  start, and the app uses the processor build instead.

  Needs Visual Studio's C++ tools and CMake, and administrator rights to install the
  Vulkan SDK when it isn't there. Slow; CI caches the result.

.NOTES
  Run from the package root:  pwsh ./scripts/build-whisper-gpu.ps1
#>
param(
    [string]$Tag = "b5454",          # keep the same as setup-whisper.ps1
    [string]$Sdk = "1.4.370.0"       # Vulkan SDK (build time only)
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "src/MeetingNotes.App/vendor/gpu"
$work = Join-Path $env:TEMP "whisper-gpu"
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $work, $out | Out-Null

function Invoke-Checked { $cmd, $rest = $args; & $cmd @rest; if ($LASTEXITCODE) { throw "$cmd failed ($LASTEXITCODE)" } }

if (-not $env:VULKAN_SDK) {
    $setup = Join-Path $work "vulkan-sdk.exe"
    Invoke-WebRequest "https://sdk.lunarg.com/sdk/download/$Sdk/windows/vulkansdk-windows-X64-$Sdk.exe" -OutFile $setup
    $p = Start-Process $setup -ArgumentList "--accept-licenses --default-answer --confirm-command install" -Wait -PassThru
    if ($p.ExitCode) { throw "Vulkan SDK setup failed ($($p.ExitCode))" }
    $env:VULKAN_SDK = "C:\VulkanSDK\$Sdk"
}

# ggml looks for the SPIR-V headers as a CMake package.
Invoke-Checked git clone -q --depth 1 --branch "vulkan-sdk-$Sdk" https://github.com/KhronosGroup/SPIRV-Headers "$work/spirv"
Invoke-Checked cmake -S "$work/spirv" -B "$work/spirv-build" "-DCMAKE_INSTALL_PREFIX=$work/prefix" -DSPIRV_HEADERS_ENABLE_TESTS=OFF
Invoke-Checked cmake --install "$work/spirv-build" --config Release

Invoke-Checked git -c core.autocrlf=false clone -q --depth 1 --branch $Tag https://github.com/ggml-org/whisper.cpp "$work/src"
Invoke-Checked git -C "$work/src" apply --ignore-whitespace (Join-Path $PSScriptRoot "whisper-prefer-dedicated-gpu.patch")

# Everything linked in, the C runtime too. A processor without AVX2 can't run this program;
# the app then uses its other build.
Invoke-Checked cmake -S "$work/src" -B "$work/build" -A x64 `
    "-DCMAKE_PREFIX_PATH=$work/prefix" -DCMAKE_POLICY_DEFAULT_CMP0091=NEW -DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded `
    -DBUILD_SHARED_LIBS=OFF -DGGML_VULKAN=ON -DGGML_NATIVE=OFF -DGGML_AVX2=ON -DGGML_OPENMP=OFF `
    -DWHISPER_BUILD_TESTS=OFF -DWHISPER_BUILD_SERVER=OFF
Invoke-Checked cmake --build "$work/build" --config Release --target whisper-cli --parallel

$exe = Get-ChildItem -Recurse "$work/build" -Filter whisper-cli.exe | Select-Object -First 1
if (-not $exe) { throw "whisper-cli.exe was not built" }
Copy-Item $exe.FullName $out -Force
Write-Host ("Built {0} ({1:0} MB)" -f (Join-Path $out "whisper-cli.exe"), ($exe.Length / 1MB))
