<#
.SYNOPSIS
Runs the unit tests and publishes BepInExUnityModKit.exe (self-contained, single file, win-x64) into .\publish.
.PARAMETER SkipTests
Publish without running the tests first.
.PARAMETER OutputDir
Output folder (default: .\publish next to this script).
.EXAMPLE
.\publish.ps1
.EXAMPLE
.\publish.ps1 -SkipTests
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [string]$OutputDir = (Join-Path $PSScriptRoot "publish")
)
$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw "The .NET SDK was not found. Install the .NET 8 SDK first." }

$exeName = "BepInExUnityModKit"
if (Get-Process -Name $exeName -ErrorAction SilentlyContinue) {
    throw "$exeName.exe is running and would block the overwrite. Close it and run this script again."
}

if (-not $SkipTests) {
    Write-Host "Running tests ..." -ForegroundColor Cyan
    dotnet test .\ModKit.sln
    if ($LASTEXITCODE -ne 0) { throw "Tests failed. Nothing was published (use -SkipTests to publish anyway)." }
}

Write-Host "Publishing to $OutputDir ..." -ForegroundColor Cyan
dotnet publish .\src\ModKit.App\ModKit.App.csproj `
    -c Release `
    -r win-x64 `
    --self-contained `
    -p:PublishSingleFile=true `
    -o $OutputDir
if ($LASTEXITCODE -ne 0) { throw "Publish failed." }

$exe = Join-Path $OutputDir "$exeName.exe"
if (-not (Test-Path $exe)) { throw "Publish finished but $exe was not found." }
$mb = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "Done: $exe ($mb MB)" -ForegroundColor Green
