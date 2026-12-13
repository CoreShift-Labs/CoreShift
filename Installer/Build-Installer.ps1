[CmdletBinding()]
param(
    [string] $DotNet = 'dotnet',
    [string] $InnoCompiler,
    [ValidatePattern('^(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})$')]
    [string] $Version,
    [string[]] $PackageSource,
    [switch] $WithoutShifter,
    [string] $OutputDirectory,
    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string] $CodeSigningThumbprint,
    [string] $SignTool,
    [uri] $TimestampServer = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $Version) {
    $desktopProject = [xml](Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'Desktop\CoreShift.Desktop.csproj'))
    $Version = $desktopProject.Project.PropertyGroup.Version
}
$dotNetExe = (Get-Command -Name $DotNet -CommandType Application).Source
$sources = foreach ($source in $PackageSource) {
    if (Test-Path -LiteralPath $source) { (Resolve-Path -LiteralPath $source).Path }
    else { $source }
}

if (-not $InnoCompiler) {
    $command = Get-Command -Name ISCC.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) {
        $InnoCompiler = $command.Source
    } else {
        $InnoCompiler = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
        if (-not (Test-Path -LiteralPath $InnoCompiler -PathType Leaf)) {
            throw 'ISCC.exe was not found. Pass -InnoCompiler with the path to Inno Setup 6.6 or newer.'
        }
    }
}
$innoExe = (Resolve-Path -LiteralPath $InnoCompiler).Path
$publisher = $null
if ($CodeSigningThumbprint) {
    if (-not $SignTool) { $SignTool = 'signtool.exe' }
    $signToolExe = (Get-Command -Name $SignTool -CommandType Application).Source
    $certificate = Get-Item -LiteralPath "Cert:\CurrentUser\My\$CodeSigningThumbprint"
    if (-not $certificate.HasPrivateKey) { throw 'The code signing certificate has no accessible private key.' }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { $publisher = [BitConverter]::ToString($sha.ComputeHash($certificate.RawData)).Replace('-', '') }
    finally { $sha.Dispose() }
}

function Sign-ReleaseFile([string] $File) {
    & $signToolExe sign /q /s My /sha1 $CodeSigningThumbprint /fd SHA256 /tr $TimestampServer.AbsoluteUri /td SHA256 $File
    if ($LASTEXITCODE -ne 0) { throw "Could not sign and timestamp '$File'." }
    & $signToolExe verify /q /pa /tw $File
    if ($LASTEXITCODE -ne 0) { throw "Could not verify the timestamped signature of '$File'." }
}

$stagingRoot = (New-Item -ItemType Directory -Path (Join-Path $repoRoot 'obj\installer') -Force).FullName
$workDir = (New-Item -ItemType Directory -Path (Join-Path $stagingRoot ([guid]::NewGuid().ToString('N')))).FullName
$outputDir = if ($OutputDirectory) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory) }
    else { Join-Path $repoRoot 'dist' }
$installerName = "CoreShift-Setup-$Version-x64.exe"
$publishDir = Join-Path $workDir 'publish'

Push-Location -LiteralPath $repoRoot
try {
    $publishArgs = @(
        'publish', 'Desktop\CoreShift.Desktop.csproj', '-c', 'Release',
        '-r', 'win-x64', '--self-contained', '--disable-build-servers', '-m:1',
        '--artifacts-path', (Join-Path $workDir 'artifacts'), '--output', $publishDir,
        "-p:Version=$Version",
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true',
        '-p:EnableSingleFileAnalyzer=false',
        "-p:RestorePackagesPath=$(Join-Path $stagingRoot 'packages')",
        "-p:NuGetLockFilePath=$(Join-Path $workDir 'packages.lock.json')",
        '-p:RestorePackagesWithLockFile=false'
    )
    foreach ($source in $sources) {
        $publishArgs += @('--source', $source)
    }
    if ($publisher) { $publishArgs += "-p:UpdatePublisherSha256=$publisher" }
    & $dotNetExe @publishArgs
    if ($LASTEXITCODE -ne 0) {
        throw ".NET publish exited with code $LASTEXITCODE."
    }

    $application = Join-Path $publishDir 'CoreShift.Desktop.exe'
    if ($publisher) { Sign-ReleaseFile $application }
    $innoArgs = @('/Qp', "/O$workDir", "/DAppVersion=$Version", "/DPublishDir=$publishDir")
    if (-not $WithoutShifter) {
        $shifterDir = Join-Path $workDir 'shifter'
        & (Join-Path $PSScriptRoot 'Prepare-Shifter.ps1') -Destination $shifterDir
        $innoArgs += "/DShifterDir=$shifterDir"
    }
    & $innoExe @innoArgs (Join-Path $PSScriptRoot 'CoreShift.iss')
    if ($LASTEXITCODE -ne 0) {
        throw "Inno Setup exited with code $LASTEXITCODE."
    }

    $builtInstaller = Join-Path $workDir $installerName
    $trust = @{}
    if ($publisher) {
        Sign-ReleaseFile $builtInstaller
        $trust.PublisherSha256 = $publisher
    }
    $verification = & (Join-Path $PSScriptRoot 'Test-Installer.ps1') -Path $builtInstaller -Tag $Version -Application $application @trust
    New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
    $installerPath = Join-Path $outputDir $installerName
    Move-Item -LiteralPath $builtInstaller -Destination $installerPath -Force
    Write-Host "SHA-256: $($verification.SHA256)"
    Get-Item -LiteralPath $installerPath
} finally {
    Pop-Location
    $resolvedWorkDir = (Resolve-Path -LiteralPath $workDir).Path
    if ((Split-Path -Parent $resolvedWorkDir) -eq $stagingRoot) {
        Remove-Item -LiteralPath $resolvedWorkDir -Recurse -Force
    }
}
