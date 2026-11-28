$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$app = 'src/iFIC.Launcher.App/iFIC.Launcher.App.csproj'
dotnet publish $app -c Release -r win-x64 --self-contained true -o artifacts/publish/win-x64
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
$zip = 'artifacts/iFIC-Launcher-win-x64.zip'
Compress-Archive -Path artifacts/publish/win-x64/* -DestinationPath $zip -Force
$portableOutput = 'artifacts/publish/win-x64-single-file'
dotnet publish $app -c Release -r win-x64 --self-contained true -o $portableOutput `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:IncludeAllContentForSelfExtract=true -p:DebugType=embedded
if ($LASTEXITCODE -ne 0) { throw 'Single-file publish failed.' }
$portable = 'artifacts/iFIC Launcher.exe'
Copy-Item (Join-Path $portableOutput 'iFIC-Launcher.exe') $portable -Force
$installer = Get-Command iscc -ErrorAction SilentlyContinue
if (-not $installer) {
    $location = Join-Path $env:ProgramFiles 'Inno Setup 6/ISCC.exe'
    if (-not (Test-Path $location)) {
        $location = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Inno Setup 6/ISCC.exe'
    }
} else { $location = $installer.Source }
if (-not (Test-Path $location)) { throw 'Install Inno Setup 6 to build the Windows installer.' }
& $location packaging/windows.iss
if ($LASTEXITCODE -ne 0) { throw 'Windows installer build failed.' }
$windowsPackages = @(Get-ChildItem artifacts -File -Filter 'iFIC-Launcher-win-x64*')
$windowsPackages += Get-Item -LiteralPath $portable
$windowsPackages |
    ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName).Hash.ToLowerInvariant(), $_.Name } |
    Set-Content artifacts/SHA256SUMS-win-x64.txt -Encoding ascii
