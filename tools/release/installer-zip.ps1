[CmdletBinding(DefaultParameterSetName = 'Build')]
param(
    [Parameter(Mandatory)][string]$CorePath,
    [Parameter(Mandatory)][string]$ZipPath,
    [Parameter(Mandatory, ParameterSetName = 'Build')]
    [ValidatePattern('^[0-9a-fA-F]{64}$')][string]$ManifestSha256,
    [Parameter(Mandatory, ParameterSetName = 'Verify')]
    [ValidatePattern('^[0-9a-fA-F]{64}$')][string]$InstallerSha256
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$verifyOnly = $PSCmdlet.ParameterSetName -eq 'Verify'
$manifestName = 'core-manifest.json'
$manifestPath = Join-Path $CorePath $manifestName
$manifestFile = Get-Item -LiteralPath $manifestPath
if ($manifestFile.PSIsContainer -or ($manifestFile.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'CORE_CARRIER_FILE_KIND'
}
if ($manifestFile.Length -lt 1 -or $manifestFile.Length -gt 1MB) { throw 'CORE_CARRIER_MANIFEST_SIZE' }
$manifestBytes = [IO.File]::ReadAllBytes($manifestPath)
$manifestHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($manifestBytes))
if (!$verifyOnly -and $manifestHash -ne $ManifestSha256) { throw 'CORE_CARRIER_FILE_HASH' }
$manifest = [Text.Encoding]::UTF8.GetString($manifestBytes) | ConvertFrom-Json
$expected = [System.Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
$expected.Add($manifestName, $manifestHash)
foreach ($file in $manifest.files) {
    $expected.Add($file.path, $file.sha256)
}

# The upload directory is Core itself. During read-only verification also
# check its actual bytes against the manifest authenticated by the accepted ZIP.
$fileCount = 0
foreach ($item in Get-ChildItem -LiteralPath $CorePath -Force -Recurse) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'CORE_CARRIER_FILE_KIND' }
    if ($item.PSIsContainer) { continue }
    $relative = [IO.Path]::GetRelativePath($CorePath, $item.FullName).Replace('\', '/')
    if (!$expected.ContainsKey($relative)) { throw 'CORE_CARRIER_FILE_SET' }
    if ($verifyOnly -and $relative -ne $manifestName -and
        (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash -ne $expected[$relative]) {
        throw 'CORE_CARRIER_FILE_HASH'
    }
    $fileCount++
}
if ($fileCount -ne $expected.Count) { throw 'CORE_CARRIER_FILE_SET' }

if (!$verifyOnly) {
    $zip = [IO.Compression.ZipFile]::Open($ZipPath, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($name in $expected.Keys) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, (Join-Path $CorePath $name), $name, [IO.Compression.CompressionLevel]::Optimal)
        }
    } finally { $zip.Dispose() }
}

$archive = [IO.File]::OpenRead($ZipPath)
try {
    if ($verifyOnly) {
        $actual = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($archive))
        if ($actual -ne $InstallerSha256) { throw 'CORE_CARRIER_INSTALLER_HASH' }
        $archive.Position = 0
    }

    $zip = [IO.Compression.ZipArchive]::new($archive, [IO.Compression.ZipArchiveMode]::Read, $true)
    try {
        foreach ($entry in $zip.Entries) {
            $sha256 = ''
            if (!$expected.Remove($entry.FullName, [ref]$sha256)) { throw 'CORE_CARRIER_FILE_SET' }
            $stream = $entry.Open()
            try { $actual = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
            finally { $stream.Dispose() }
            if ($actual -ne $sha256) { throw 'CORE_CARRIER_FILE_HASH' }
        }
        if ($expected.Count -ne 0) { throw 'CORE_CARRIER_FILE_SET' }
    } finally { $zip.Dispose() }
} finally { $archive.Dispose() }

if ($verifyOnly) {
    @{
        kind = 'core-package-verification'
        version = $manifest.version
        sourceCommit = $manifest.sourceCommit
        coreManifestSha256 = $manifestHash.ToLowerInvariant()
        installerSha256 = $InstallerSha256.ToLowerInvariant()
        payloadFiles = $fileCount - 1
    } | ConvertTo-Json -Compress
}
