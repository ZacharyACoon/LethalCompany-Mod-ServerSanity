# Builds the mod with docker-build-bepinex-mod.ps1, then replaces its folder in a Thunderstore Mod Manager profile with the built package:
#   <profile>\BepInEx\plugins\ZacharyACoon-ServerSanity
# Usage: .\docker-build-install-thunderstore-profile.ps1 "Zac"
# Needs Docker running. Close the game first.

param([Parameter(Mandatory)][string]$ProfileName)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$ProfileDir = "$env:APPDATA\Thunderstore Mod Manager\DataFolder\LethalCompany\profiles\$ProfileName"

#if (Get-Process 'Lethal Company' -ErrorAction SilentlyContinue) { throw 'Close Lethal Company first.' }
if (-not (Test-Path "$ProfileDir\BepInEx")) { throw "BepInEx not found in $ProfileDir" }

& "$PSScriptRoot\docker-build-bepinex-mod.ps1"
$zip = Get-Item "$PSScriptRoot\build\thunderstore.io\lethalcompany_zacharyacoon_serversanity_v*.zip"
if (-not $zip) { throw 'The build made no Thunderstore package.' }

$plugins = "$ProfileDir\BepInEx\plugins"
$modDir = "$plugins\ZacharyACoon-ServerSanity"
if (Test-Path $modDir) { Remove-Item $modDir -Recurse -Force }
Expand-Archive $zip.FullName $modDir
# the mod manager puts the contents of the package's plugins folder directly in the mod folder
Move-Item "$modDir\plugins\*" $modDir
Remove-Item "$modDir\plugins"
