#Requires -Version 7
# Builds sbx-voice.exe (CLI) and sbx-voiced.exe (server without window) with Native AOT and packs them as
# dist/sbx-voice-<version>-win-x64.zip (the winget installer). Needs the .NET 10 SDK and the
# "Desktop development with C++" workload (Native AOT linker).
param([string]$Version)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$proj = Join-Path $root 'src/SbxVoice/SbxVoice.csproj'
$out = Join-Path $root 'dist'
$stage = Join-Path $out 'stage'
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
$common = @('-c', 'Release', '-r', 'win-x64', '--nologo')
if ($Version) { $common += "-p:Version=$Version" }

dotnet publish $proj @common -o $stage -p:IntermediateOutputPath=obj/cli/
if ($LASTEXITCODE) { throw 'publish sbx-voice failed' }
dotnet publish $proj @common -o $stage -p:Server=true -p:IntermediateOutputPath=obj/server/
if ($LASTEXITCODE) { throw 'publish sbx-voiced failed' }

if (-not $Version) { $Version = (& (Join-Path $stage 'sbx-voice.exe') --version).Trim() }
Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'README.md') $stage
$zip = Join-Path $out "sbx-voice-$Version-win-x64.zip"
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
Get-ChildItem $stage | Format-Table Name, Length
Write-Host "$zip  SHA256 $((Get-FileHash $zip).Hash)"
