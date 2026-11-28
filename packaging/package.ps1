$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$app = 'src/iFIC.Launcher.App/iFIC.Launcher.App.csproj'
$version = dotnet msbuild $app -nologo -getProperty:Version
if ($LASTEXITCODE -ne 0 -or $version -notmatch '^\d+\.\d+\.\d+(?:-[\w.-]+)?(?:\+[\w.-]+)?$') {
    throw 'Could not read the launcher version.'
}
$portableOutput = 'artifacts/publish/win-x64-single-file'
dotnet publish $app -c Release -r win-x64 --self-contained true -o $portableOutput `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:IncludeAllContentForSelfExtract=true -p:DebugType=embedded
if ($LASTEXITCODE -ne 0) { throw 'Single-file publish failed.' }
$portableName = "ific launcher - $version.exe"
$portable = Join-Path 'artifacts' $portableName
Copy-Item -LiteralPath (Join-Path $portableOutput 'iFIC-Launcher.exe') -Destination $portable -Force
$hash = (Get-FileHash -LiteralPath $portable -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $portableName" | Set-Content artifacts/SHA256SUMS-win-x64.txt -Encoding ascii
