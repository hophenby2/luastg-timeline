$ErrorActionPreference = "Stop"
Set-Location (Join-Path $PSScriptRoot "..")
$out = Join-Path $PWD "artifacts/LuaSTG-Timeline-win-x64"
dotnet publish LuaSTGTimeline.csproj -c Release -r win-x64 --self-contained true -o $out
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Compress-Archive -Path $out -DestinationPath "$out.zip" -Force
