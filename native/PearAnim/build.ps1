# Builds PearAnim.dll (the native Rust D3D11 + DirectComposition animation engine) into native\PearAnim\out.
#
# Needs Rust (stable toolchain):
#   winget install Rustlang.Rustup
# Or install from https://rustup.rs/
#
#   powershell -ExecutionPolicy Bypass -File native\PearAnim\build.ps1 [-OutDir path]

param([string]$OutDir)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $OutDir) { $OutDir = Join-Path $here 'out' }
New-Item -ItemType Directory -Force $OutDir | Out-Null

$cmd = Get-Command cargo -ErrorAction SilentlyContinue
$cargo = if ($cmd) { $cmd.Source } else { $null }
if (-not $cargo) {
    $fallback = Join-Path $env:USERPROFILE '.cargo\bin\cargo.exe'
    if (Test-Path $fallback) {
        $cargo = $fallback
        $env:PATH = "$(Split-Path -Parent $fallback);$env:PATH"
    }
}
if (-not $cargo) { throw 'Rust (cargo) was not found. Install it from https://rustup.rs/ or via winget install Rustlang.Rustup.' }

Push-Location $here
try {
    & $cargo build --release --locked
    if ($LASTEXITCODE -ne 0) { throw 'Compiling PearAnim failed.' }
}
finally {
    Pop-Location
}

$built = Join-Path $here 'target\release\PearAnim.dll'
if (-not (Test-Path $built)) { throw "Expected $built was not produced." }
$dest = Join-Path $OutDir 'PearAnim.dll'
Copy-Item -Path $built -Destination $dest -Force
Write-Host "Built $dest ($([math]::Round((Get-Item $dest).Length / 1KB, 1)) KB)" -ForegroundColor Green
