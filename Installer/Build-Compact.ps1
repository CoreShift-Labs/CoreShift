[CmdletBinding()]
param(
    [string] $OutputDirectory,
    [string[]] $PackageSource
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'Desktop\CoreShift.Desktop.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root 'dist\Compact' }
$output = (New-Item -Path $OutputDirectory -ItemType Directory -Force).FullName
$stage = Join-Path $root ('obj\compact\' + [guid]::NewGuid().ToString('N'))
$publish = Join-Path $stage 'publish'
$archive = Join-Path $output "CoreShift-Compact-$version-x64.zip"
$publishArgs = @(
    'publish', $project, '-c', 'Release', '-r', 'win-x64', '-p:SelfContained=false', '-p:PublishSelfContained=false',
    '--disable-build-servers', '--artifacts-path', (Join-Path $stage 'artifacts'),
    '--output', $publish, '-p:PublishSingleFile=true', '-p:EnableSingleFileAnalyzer=false',
    '-p:DebugType=None', '-p:DebugSymbols=false', '-p:RestorePackagesWithLockFile=false',
    "-p:NuGetLockFilePath=$(Join-Path $stage 'packages.lock.json')"
)
foreach ($source in $PackageSource) {
    $publishArgs += @('--source', $source)
}
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "Compact publish failed ($LASTEXITCODE)." }

foreach ($file in 'CoreShift.Desktop.exe', 'ThirdPartyNotices.txt', 'WebView2-License.txt', 'WebView2-Notice.txt', 'LibreHardwareMonitorLib.dll', 'WebView2Loader.dll') {
    if (-not (Test-Path -LiteralPath (Join-Path $publish $file) -PathType Leaf)) { throw "Missing $file" }
}
if (Test-Path -LiteralPath (Join-Path $publish 'coreclr.dll')) { throw 'Unexpected bundled runtime.' }

@'
CoreShift для Windows x64
Распакуйте архив целиком. Запустите CoreShift.Desktop.exe.
Требуется Microsoft .NET Desktop Runtime 11 x64.
https://dotnet.microsoft.com/download/dotnet/11.0

Программа хранит настройки в профиле Windows. Установка и постоянные права
администратора не нужны. Для отдельных изменений Windows запросит повышение прав.
Встроенная справка работает без модели Шифтера.
'@ | Set-Content -LiteralPath (Join-Path $publish 'START.txt') -Encoding UTF8

Add-Type -AssemblyName System.IO.Compression.FileSystem
$tempZip = Join-Path $stage 'compact.zip'
[System.IO.Compression.ZipFile]::CreateFromDirectory($publish, $tempZip)
Copy-Item -LiteralPath $tempZip -Destination $archive -Force
Get-Item -LiteralPath $archive | Select-Object FullName, Length
