param(
    [Parameter(Mandatory)][string]$CorePath,
    [Parameter(Mandatory)][string]$ZipPath,
    [Parameter(Mandatory)][string]$ManifestSha256
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# The caller has already validated this build's manifest and run the native verifier.
$manifestName = 'core-manifest.json'
$manifest = Get-Content -LiteralPath (Join-Path $CorePath $manifestName) -Raw | ConvertFrom-Json
$expected = [System.Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
$expected.Add($manifestName, $ManifestSha256)
foreach ($file in $manifest.files) {
    $expected.Add($file.path, $file.sha256)
}

# The production upload directory is Core itself. Verify it contains only declared files.
$fileCount = 0
foreach ($item in Get-ChildItem -LiteralPath $CorePath -Force -Recurse) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'CORE_CARRIER_FILE_KIND' }
    if ($item.PSIsContainer) { continue }
    $relative = [IO.Path]::GetRelativePath($CorePath, $item.FullName).Replace('\', '/')
    if (!$expected.ContainsKey($relative)) { throw 'CORE_CARRIER_FILE_SET' }
    $fileCount++
}
if ($fileCount -ne $expected.Count) { throw 'CORE_CARRIER_FILE_SET' }

$zip = [IO.Compression.ZipFile]::Open($ZipPath, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($name in $expected.Keys) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip, (Join-Path $CorePath $name), $name, [IO.Compression.CompressionLevel]::Optimal)
    }
} finally { $zip.Dispose() }

$zip = [IO.Compression.ZipFile]::OpenRead($ZipPath)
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
