<#
.SYNOPSIS
Builds a BepInEx plugin, deploys it into the game's BepInEx\plugins\<DeployFolder> folder and/or packs a release zip.
Generic: copy it unchanged next to any plugin .csproj that uses the project.txt build setup.
The script never closes the game on its own (unsaved game progress could be lost): see -CloseGame.
.PARAMETER Project
The .csproj to build. Default: the one in this folder that uses project.txt (needed only if there are several).
.PARAMETER GameDir
Game folder (with the .exe, BepInEx and the <Game>_Data folder). Default: line 3 of project.txt, else gamepath.txt in a parent folder.
.PARAMETER Publish
Also create dist\<AssemblyName>-v<Version>.zip for a release page. Extracting it into the game folder puts the plugin at
BepInEx\plugins\<DeployFolder>\ (DLL, plus README.md / LICENSE when they exist).
.PARAMETER NoDeploy
Do not copy the DLL into the game folder (use it together with -Publish, or to only compile).
.PARAMETER CloseGame
If the game is running, close it without asking so the DLL can be copied. Without this switch: an interactive console asks
"Close the game now? (y/N)"; a non-interactive run only prints a warning, skips the copy and exits with code 2.
.EXAMPLE
.\build-and-deploy.ps1
.EXAMPLE
.\build-and-deploy.ps1 -GameDir "D:\Games\MyGame"
.EXAMPLE
.\build-and-deploy.ps1 -Publish -NoDeploy
.EXAMPLE
.\build-and-deploy.ps1 -CloseGame
#>
[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$Project,
    [string]$GameDir,
    [switch]$Publish,
    [switch]$NoDeploy,
    [switch]$CloseGame
)
$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot

# --- which project ---
if (-not $Project) {
    $candidates = @(Get-ChildItem -Path $PSScriptRoot -Filter "*.csproj" | Where-Object { (Get-Content $_.FullName -Raw) -match "project\.txt" })
    if ($candidates.Count -ne 1) {
        throw "Found $($candidates.Count) .csproj files using project.txt in $PSScriptRoot. Pick one with -Project <name>.csproj."
    }
    $Project = $candidates[0].Name
}

# --- ask MSBuild for the resolved settings (name, version and game folder from project.txt, output path) ---
$msbuildArgs = @("msbuild", $Project, "-p:Configuration=$Configuration",
    "-getProperty:GameDir", "-getProperty:TargetPath",
    "-getProperty:AssemblyName", "-getProperty:DeployFolder", "-getProperty:Version")
if ($GameDir) { $msbuildArgs += "-p:GameDir=$GameDir" }
$props = (dotnet @msbuildArgs | Out-String | ConvertFrom-Json).Properties
if ($LASTEXITCODE -ne 0) { throw "Could not read the project settings from $Project." }
$GameDir = $props.GameDir

# --- build (the csproj's own deploy is skipped; this script deploys with a running-game check) ---
$buildArgs = @("build", $Project, "--configuration", $Configuration, "-p:DeployToGame=false")
if ($GameDir) { $buildArgs += "-p:GameDir=$GameDir" }
dotnet @buildArgs
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

$dll = Get-Item -Path $props.TargetPath
$exitCode = 0

if (-not $NoDeploy) {
    if (-not $GameDir) { throw "No game folder. Put it on line 3 of project.txt (or in a gamepath.txt in a parent folder), or use -GameDir <folder>." }

    # Is the game running? Its process is named after the "<Name>_Data" folder next to the .exe.
    $procs = @()
    $name = $null
    $dataDir = Get-ChildItem -Path $GameDir -Directory -Filter "*_Data" -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($dataDir) {
        $name = $dataDir.Name -replace "_Data$", ""
        $procs = @(Get-Process -Name $name -ErrorAction SilentlyContinue)
    }

    $canDeploy = $true
    if ($procs.Count -gt 0) {
        $close = $CloseGame.IsPresent
        if (-not $close -and [Environment]::UserInteractive -and -not [Console]::IsInputRedirected) {
            $close = (Read-Host "$name.exe is running. Close the game now? Unsaved progress is lost (y/N)") -match '^(y|yes|j|ja)$'
        }
        if ($close) {
            Write-Host "Closing $name.exe ..." -ForegroundColor Yellow
            $procs | Stop-Process -Force
            $procs | Wait-Process -Timeout 15 -ErrorAction SilentlyContinue   # wait until the DLL is released
        } else {
            Write-Warning "$name.exe is running, so the DLL cannot be replaced. Deploy skipped. Close the game and run again, or use -CloseGame."
            $canDeploy = $false
            $exitCode = 2
        }
    }

    if ($canDeploy) {
        $target = Join-Path $GameDir ("BepInEx\plugins\" + $props.DeployFolder)
        New-Item -ItemType Directory -Force -Path $target | Out-Null
        Copy-Item -Path $dll.FullName -Destination $target -Force

        # Compare content, not timestamps: the copy keeps the built file's timestamp.
        $deployed = Join-Path $target $dll.Name
        if ((Get-FileHash $dll.FullName).Hash -ne (Get-FileHash $deployed).Hash) {
            Write-Warning "$deployed differs from the build output."
            $exitCode = 2
        } else {
            Write-Host "Deployed $($dll.Name) ($((Get-Item $deployed).VersionInfo.FileVersion)) to $target" -ForegroundColor Green
        }
    }
}

if ($Publish) {
    $distDir = Join-Path $PSScriptRoot "dist"
    New-Item -ItemType Directory -Force -Path $distDir | Out-Null
    $zipPath = Join-Path $distDir "$($props.AssemblyName)-v$($props.Version).zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

    $pluginEntry = "BepInEx/plugins/$($props.DeployFolder)"
    $files = @(@{ Source = $dll.FullName; Entry = "$pluginEntry/$($dll.Name)" })
    foreach ($doc in @("README.md", "LICENSE")) {
        $docPath = Join-Path $PSScriptRoot $doc
        if (Test-Path $docPath) { $files += @{ Source = $docPath; Entry = "$pluginEntry/$doc" } }
    }

    # Entries are written with forward slashes (Windows PowerShell's Compress-Archive uses backslashes, which breaks on other unzip tools).
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($f in $files) {
            [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $f.Source, $f.Entry, [System.IO.Compression.CompressionLevel]::Optimal)
        }
    }
    finally {
        $zip.Dispose()
    }
    Write-Host "Release zip: $zipPath ($($files.Count) files)" -ForegroundColor Green
}

exit $exitCode
