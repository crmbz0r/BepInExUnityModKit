<#
.SYNOPSIS
Runs the unit tests and publishes BepInExUnityModKit.exe (self-contained, single file, win-x64) into .\publish.
With -Release it also pushes main and the tag v<Version> to GitHub, which starts the release workflow
(.github/workflows/release.yml builds the exe on GitHub and creates the release with the zip and SHA256SUMS.txt).
.PARAMETER SkipTests
Publish without running the tests first (not allowed with -Release).
.PARAMETER OutputDir
Output folder (default: .\publish next to this script).
.PARAMETER Release
After a successful local build: check that everything is committed, the CHANGELOG has an entry for the version in
src\ModKit.App\ModKit.App.csproj and the tag does not exist yet, then ask, push main and push the tag v<Version>.
.PARAMETER Remote
Git remote to release to (default: origin).
.EXAMPLE
.\publish.ps1
.EXAMPLE
.\publish.ps1 -SkipTests
.EXAMPLE
.\publish.ps1 -Release
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [string]$OutputDir = (Join-Path $PSScriptRoot "publish"),
    [switch]$Release,
    [string]$Remote = "origin"
)
$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw "The .NET SDK was not found. Install the .NET 8 SDK first." }

$exeName = "BepInExUnityModKit"
if (Get-Process -Name $exeName -ErrorAction SilentlyContinue) {
    throw "$exeName.exe is running and would block the overwrite. Close it and run this script again."
}

# ---------- release pre-checks (before spending time on the build) ----------
if ($Release) {
    if ($SkipTests) { throw "-Release always runs the tests; drop -SkipTests." }
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) { throw "git was not found." }

    $xml = [xml](Get-Content .\src\ModKit.App\ModKit.App.csproj)
    $version = ($xml.Project.PropertyGroup.Version | Where-Object { $_ }) | Select-Object -First 1
    if (-not $version) { throw "No <Version> found in src\ModKit.App\ModKit.App.csproj." }
    $tag = "v$version"

    $branch = (git rev-parse --abbrev-ref HEAD).Trim()
    if ($branch -ne "main") { throw "Releases are made from main (current branch: $branch)." }
    $dirty = git status --porcelain
    if ($dirty) { throw "There are uncommitted changes. Commit them first:`n$($dirty -join "`n")" }

    if (-not (Select-String -Path .\CHANGELOG.md -Pattern "^## $([regex]::Escape($version))\s*$" -Quiet)) {
        throw "CHANGELOG.md has no '## $version' heading. Rename '## Unreleased' to '## $version' (and commit) first."
    }

    if (git tag --list $tag) { throw "Tag $tag already exists locally. Bump <Version> in ModKit.App.csproj for a new release." }
    $remoteTag = git ls-remote --tags $Remote "refs/tags/$tag"
    if ($LASTEXITCODE -ne 0) { throw "Could not reach the remote '$Remote' (git ls-remote failed)." }
    if ($remoteTag) { throw "Tag $tag already exists on $Remote. Bump <Version> in ModKit.App.csproj for a new release." }
    Write-Host "Release $tag from main to $Remote ($(git remote get-url $Remote))" -ForegroundColor Cyan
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

# ---------- release: push main + tag; GitHub Actions builds and publishes the release ----------
if ($Release) {
    $answer = Read-Host "Push main and tag $tag to $Remote now? This publishes the release. (y/N)"
    if ($answer -notmatch '^(y|yes)$') { Write-Host "Not released. Nothing was pushed." -ForegroundColor Yellow; return }

    git push $Remote main
    if ($LASTEXITCODE -ne 0) { throw "git push of main failed (nothing was tagged)." }
    git tag -a $tag -m "Release $tag"
    if ($LASTEXITCODE -ne 0) { throw "git tag failed." }
    git push $Remote $tag
    if ($LASTEXITCODE -ne 0) { throw "git push of $tag failed. The tag exists locally; retry with: git push $Remote $tag" }

    $url = (git remote get-url $Remote) -replace '\.git$', ''
    if ($url -like "https://github.com/*") {
        Write-Host "Pushed. The release workflow is running: $url/actions" -ForegroundColor Green
        Write-Host "When it is green, the release is at: $url/releases/tag/$tag" -ForegroundColor Green
    } else {
        Write-Host "Pushed $tag to $url." -ForegroundColor Green
    }
}
