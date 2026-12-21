<#
.SYNOPSIS
  Publishes self-contained, single-file win-x64 builds (GUI + CLI) into dist\win-x64
  and zips them to dist\SteamIdPatcher-win-x64.zip.

.DESCRIPTION
  Self-contained means the .NET 10 runtime is bundled inside the exe, so it runs
  on Windows PCs WITHOUT .NET installed. WPF native libraries are bundled via
  IncludeNativeLibrariesForSelfExtract. Do NOT enable PublishTrimmed (unsupported
  for WPF). The profiles\ folder is copied next to the exes automatically
  (csproj Content items) and MUST stay beside them — extract the whole zip.

  Note: unsigned single-file exes may trigger Windows SmartScreen on first run.
#>
param(
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$out = Join-Path $repo 'dist\win-x64'
$zip = Join-Path $repo 'dist\SteamIdPatcher-win-x64.zip'

$common = @(
    '-c', $Configuration,
    '-r', 'win-x64',
    '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true',
    '-p:DebugType=None',
    '-p:DebugSymbols=false'
)

Write-Host "Publishing GUI (self-contained, win-x64) -> $out"
dotnet publish (Join-Path $repo 'src\SteamIdPatcher.Gui\SteamIdPatcher.Gui.csproj') @common -o $out
if ($LASTEXITCODE -ne 0) { throw "GUI publish failed (exit $LASTEXITCODE)" }

Write-Host "Publishing CLI (self-contained, win-x64) -> $out"
dotnet publish (Join-Path $repo 'src\SteamIdPatcher.Cli\SteamIdPatcher.Cli.csproj') @common -o $out
if ($LASTEXITCODE -ne 0) { throw "CLI publish failed (exit $LASTEXITCODE)" }

$guiExe = Join-Path $out 'SteamIdPatcher.Gui.exe'
$cliExe = Join-Path $out 'SteamIdPatcher.Cli.exe'
$profilesDir = Join-Path $out 'profiles'
if (-not (Test-Path $guiExe)) { throw "Missing expected output: $guiExe" }
if (-not (Test-Path $cliExe)) { throw "Missing expected output: $cliExe" }
$profileCount = (Get-ChildItem $profilesDir -Filter *.json -ErrorAction SilentlyContinue | Measure-Object).Count
if ($profileCount -eq 0) { throw "No profiles copied to $profilesDir (csproj Content items should handle this)" }

Write-Host "GUI exe: $guiExe ($([math]::Round((Get-Item $guiExe).Length / 1MB, 1)) MB)"
Write-Host "CLI exe: $cliExe ($([math]::Round((Get-Item $cliExe).Length / 1MB, 1)) MB)"
Write-Host "Profiles: $profileCount json file(s) in $profilesDir"

if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $guiExe, $cliExe, $profilesDir -DestinationPath $zip
Write-Host "Zip: $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB)"
Write-Host "Users: extract the whole zip (keep profiles\ beside the exes) before launching."
