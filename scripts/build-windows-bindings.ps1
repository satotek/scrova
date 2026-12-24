#Requires -Version 5.1
<#
.SYNOPSIS
Builds scrova_ffi.dll and generates UniFFI C# bindings for apps/windows/Scrova.Core.
.DESCRIPTION
Builds for x64 unless -Target says otherwise, because Scrova.csproj defaults to x64 even on an
ARM64 PC. build-windows-bindings.sh builds for the host instead: it only serves the tests.
.PARAMETER Target
Rust target triple of the DLL. The app looks for it under target\<triple>.
.EXAMPLE
.\scripts\build-windows-bindings.ps1 -Debug
.\scripts\build-windows-bindings.ps1 -Target aarch64-pc-windows-msvc
#>
param(
    [switch]$Debug,
    [string]$Target = "x86_64-pc-windows-msvc"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$Root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Push-Location $Root
try {
    $CargoProfile = if ($Debug) { "debug" } else { "release" }
    $BindgenRepo = "https://github.com/NordSecurity/uniffi-bindgen-cs"
    # Shared with build-windows-bindings.sh, so both generate from the same version.
    $BindgenTag = (Get-Content -Raw (Join-Path $PSScriptRoot "uniffi-bindgen-cs-version.txt")).Trim()
    $ToolsDir = Join-Path $Root "target\tools"
    $Bindgen = Join-Path $ToolsDir "bin\uniffi-bindgen-cs.exe"
    $Stamp = Join-Path $ToolsDir ".uniffi-bindgen-cs-tag"

    $CurrentTag = if (Test-Path $Stamp) { (Get-Content -Raw $Stamp).Trim() } else { "" }
    if (-not (Test-Path $Bindgen) -or $CurrentTag -ne $BindgenTag) {
        New-Item -ItemType Directory -Force -Path $ToolsDir | Out-Null
        cargo install `
            --git $BindgenRepo `
            --tag $BindgenTag `
            --locked `
            --force `
            --root $ToolsDir `
            uniffi-bindgen-cs
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        Set-Content -Path $Stamp -Value $BindgenTag -NoNewline
    }

    $CargoArgs = @("build", "-p", "scrova-ffi", "--lib", "--target", $Target)
    if (-not $Debug) {
        $CargoArgs += "--release"
    }
    cargo @CargoArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $LibPath = Join-Path $Root "target\$Target\$CargoProfile\scrova_ffi.dll"
    if (-not (Test-Path $LibPath)) {
        throw "missing $LibPath"
    }

    $OutDir = Join-Path $Root "apps\windows\Scrova.Core\Generated"
    if (Test-Path $OutDir) {
        Remove-Item -Recurse -Force $OutDir
    }
    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

    & $Bindgen --library --no-format --out-dir $OutDir $LibPath
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    foreach ($Expected in @("scrova_core.cs", "scrova_ffi.cs")) {
        $ExpectedPath = Join-Path $OutDir $Expected
        if (-not (Test-Path $ExpectedPath)) {
            throw "expected C# binding was not generated: $ExpectedPath"
        }
    }
}
finally {
    Pop-Location
}
