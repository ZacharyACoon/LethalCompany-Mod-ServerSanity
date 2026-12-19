# Packages build/bepinex/mod_*.dll for thunderstore.io into build/thunderstore.io/. Runs with pwsh (Dockerfile, release workflow).
$ErrorActionPreference = 'Stop'
$dll = Get-Item "$PSScriptRoot/build/bepinex/mod_*.dll"
$version = $dll.Name -replace '.*_v(\d+\.\d+\.\d+).*', '$1'  # Thunderstore needs plain X.Y.Z: 1.2.4-dev -> 1.2.4
$hash = $dll.BaseName.Split('_')[-1].Substring(0, 16)
$stage = Join-Path ([IO.Path]::GetTempPath()) 'thunderstore'
Copy-Item "$PSScriptRoot/src/thunderstore.io-mod_template" $stage -Recurse
Copy-Item "$PSScriptRoot/README.md" $stage
Copy-Item $dll (New-Item "$stage/plugins" -ItemType Directory)
(Get-Content "$stage/manifest.json" -Raw).Replace('"0.0.0"', "`"$version`"") | Set-Content "$stage/manifest.json" -NoNewline
New-Item "$PSScriptRoot/build/thunderstore.io" -ItemType Directory -Force | Out-Null
Compress-Archive "$stage/*" "$PSScriptRoot/build/thunderstore.io/lethalcompany_zacharyacoon_serversanity_v${version}_$hash.zip" -Force
