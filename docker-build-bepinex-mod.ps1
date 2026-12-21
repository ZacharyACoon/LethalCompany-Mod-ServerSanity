# Builds the BepInEx mod and its Thunderstore package in Docker into build:
#   build\bepinex\mod_zacharyacoon_server-sanity_v{version}_{first 8 hex of the sha256}.dll
#   build\thunderstore.io\lethalcompany_zacharyacoon_serversanity_v{version}_{first 8 hex of the sha256}.zip

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$out = "$PSScriptRoot/build"
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
New-Item $out -ItemType Directory -Force | Out-Null
docker build --target bepinex-mod --output "type=local,dest=$out" $PSScriptRoot
