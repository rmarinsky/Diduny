<#
.SYNOPSIS
  Builds whisper.cpp v1.9.5 and the diduny_whisper shim from source (spec 10 §9.2).
.DESCRIPTION
  Needs Visual Studio 2022 Build Tools (C++ workload), CMake and Git; -Vulkan also needs the Vulkan SDK.
  Output: windows/native/whisper/out/<rid>/ (gitignored). -Install copies the dlls over prebuilt/<rid>/.
.EXAMPLE
  ./build.ps1 -Arch x64 -Vulkan
  ./build.ps1 -Arch arm64
#>
param(
    [ValidateSet('x64', 'arm64')] [string] $Arch = 'x64',
    [switch] $Vulkan,
    [switch] $Install
)

$ErrorActionPreference = 'Stop'
$Tag = 'v1.9.5'
$Here = $PSScriptRoot
$Work = Join-Path $Here "out/src-$Tag"
$Rid = "win-$Arch"
$Build = Join-Path $Here "out/build-$Rid"
$Out = Join-Path $Here "out/$Rid"

if (-not (Test-Path $Work)) {
    git clone --depth 1 --branch $Tag https://github.com/ggml-org/whisper.cpp.git $Work
}

$cmakeArch = @{ x64 = 'x64'; arm64 = 'ARM64' }[$Arch]
$flags = @(
    '-DBUILD_SHARED_LIBS=ON', '-DWHISPER_BUILD_TESTS=OFF', '-DWHISPER_BUILD_EXAMPLES=OFF',
    '-DGGML_NATIVE=OFF', '-DGGML_BACKEND_DL=ON', '-DGGML_CPU_ALL_VARIANTS=ON'
)
# Q21: x64 CPU + Vulkan (dynamic backend, CPU fallback); arm64 CPU only; no CUDA.
if ($Vulkan -and $Arch -eq 'x64') { $flags += '-DGGML_VULKAN=ON' }

cmake -S $Work -B $Build -G 'Visual Studio 17 2022' -A $cmakeArch @flags
cmake --build $Build --config Release --parallel

New-Item -ItemType Directory -Force $Out | Out-Null
Get-ChildItem (Join-Path $Build 'bin/Release') -Filter '*.dll' | Where-Object { $_.Name -match '^(whisper|ggml.*)\.dll$' } |
    Copy-Item -Destination $Out

# The shim, linked against the import libraries of this build.
$lib = Join-Path $Build 'src/Release/whisper.lib'
$ggmlLib = Join-Path $Build 'ggml/src/Release/ggml.lib'
$inc = @("/I$(Join-Path $Work 'include')", "/I$(Join-Path $Work 'ggml/include')")
Push-Location $Out
try {
    cl /nologo /O2 /LD /MD @inc (Join-Path $Here 'diduny_whisper.c') $lib $ggmlLib /Fe:diduny_whisper.dll
}
finally {
    Pop-Location
}

dumpbin /exports (Join-Path $Out 'diduny_whisper.dll') | Select-String ' dw_'

if ($Install) {
    $dest = Join-Path $Here "prebuilt/$Rid"
    Remove-Item (Join-Path $dest '*.dll')
    Copy-Item (Join-Path $Out '*.dll') $dest
    Write-Host "Copied to $dest; update the hashes in README.md."
}
