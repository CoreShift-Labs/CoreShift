[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Path,
    [Parameter(Mandatory)]
    [ValidatePattern('^v?(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})$', Options = 'None')]
    [string] $Tag,
    [string] $Application,
    [ValidatePattern('^[0-9a-fA-F]{64}$')]
    [string] $Sha256,
    [ValidatePattern('^[0-9a-fA-F]{64}$')]
    [string] $PublisherSha256
)

$ErrorActionPreference = 'Stop'
$version = $Tag.TrimStart('v')
$expectedName = "CoreShift-Setup-$version-x64.exe"
$installer = Get-Item -LiteralPath $Path
if ($installer -isnot [System.IO.FileInfo] -or $installer.Name -cne $expectedName) {
    throw "Expected installer '$expectedName' for tag '$Tag'."
}
if ($installer.Length -le 0 -or $installer.Length -gt 2000000000) {
    throw "Installer '$expectedName' is outside the size range supported by the CoreShift updater."
}

$metadata = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($installer.FullName)
$fileVersion = '{0}.{1}.{2}.{3}' -f $metadata.FileMajorPart, $metadata.FileMinorPart, $metadata.FileBuildPart, $metadata.FilePrivatePart
if (([string]$metadata.FileDescription).TrimEnd() -cne 'CoreShift Setup' -or $fileVersion -cne "$version.0" -or
    ([string]$metadata.ProductVersion).TrimEnd() -cne $version) {
    throw "Installer metadata in '$($installer.Name)' does not match tag '$Tag'."
}

if ($Application) {
    $publishedApp = Get-Item -LiteralPath $Application
    if ($publishedApp -isnot [System.IO.FileInfo] -or $publishedApp.Name -cne 'CoreShift.Desktop.exe') {
        throw 'Expected the published CoreShift.Desktop.exe.'
    }
    $appMetadata = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($publishedApp.FullName)
    $appVersion = '{0}.{1}.{2}.{3}' -f $appMetadata.FileMajorPart, $appMetadata.FileMinorPart, $appMetadata.FileBuildPart, $appMetadata.FilePrivatePart
    if ($appVersion -cne "$version.0") {
        throw "Application file version '$appVersion' does not match tag '$Tag'."
    }
}

if ($PublisherSha256) {
    $files = @($installer)
    if ($Application) { $files += $publishedApp }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        foreach ($file in $files) {
            $signature = Get-AuthenticodeSignature -LiteralPath $file.FullName
            if ($signature.Status -ne 'Valid' -or -not $signature.SignerCertificate -or -not $signature.TimeStamperCertificate) {
                throw "Invalid or untimestamped Authenticode signature on '$($file.Name)'."
            }
            $actual = [BitConverter]::ToString($sha.ComputeHash($signature.SignerCertificate.RawData)).Replace('-', '')
            if ($actual -ne $PublisherSha256) { throw "Unexpected publisher on '$($file.Name)'." }
        }
    } finally { $sha.Dispose() }
}

$hash = (Get-FileHash -LiteralPath $installer.FullName -Algorithm SHA256).Hash
if ($Sha256 -and $hash -ne $Sha256) {
    throw "SHA-256 mismatch for '$($installer.Name)'."
}

[pscustomobject]@{ Path = $installer.FullName; Version = $version; SHA256 = $hash }
