# Builds the BepInEx mod with docker-build-bepinex-mod.ps1, then installs it into the game:
#   <game>\BepInEx\plugins\mod_zacharyacoon_server-sanity_v{version}_{first 8 hex of the sha256}.dll
# Needs Docker running. Close the game first.

param([string]$GameDir = 'C:\Program Files (x86)\Steam\steamapps\common\Lethal Company')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

#if (Get-Process 'Lethal Company' -ErrorAction SilentlyContinue) { throw 'Close Lethal Company first.' }
if (-not (Test-Path "$GameDir\BepInEx")) { throw "BepInEx not found in $GameDir" }

& "$PSScriptRoot\docker-build-bepinex-mod.ps1"
# remove and replace earlier dlls of this mod
$plugins = "$GameDir\BepInEx\plugins"
New-Item -ItemType Directory -Force $plugins | Out-Null
Remove-Item "$plugins\mod_zacharyacoon_server-sanity_v*.dll" -Force -ErrorAction SilentlyContinue
Copy-Item "$PSScriptRoot\build\bepinex\mod_zacharyacoon_server-sanity_v*.dll" $plugins
