#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$LiteralPath,
    [Parameter(Mandatory)][string]$MetadataAssetId,
    [Parameter(Mandatory)][string]$DataAssetId,
    [Parameter(Mandatory)][ValidateRange(1, [long]::MaxValue)][long]$MaximumBytes,
    [switch]$FingerprintOnly,
    [ValidateRange(1, [long]::MaxValue)][long]$DataOffset,
    [ValidateRange(1, [long]::MaxValue)][long]$DataBytes
)

$ErrorActionPreference = 'Stop'
$package = Get-Item -LiteralPath $LiteralPath
if ($package -isnot [IO.FileInfo]) { throw 'A local package file is required.' }
if (-not ('SkylinesLink.Mod.Native.NativeSavePackage' -as [type])) {
    Import-Module (Join-Path $PSScriptRoot 'silent-game-start.psm1')
    $installation = Get-SkylinesLinkSteamInstallation
    $zip = Join-Path $installation.GameDirectory 'Cities2_Data/Managed/ICSharpCode.SharpZipLib.dll'
    Add-Type -Path $zip
    $referenceFiles = @('mscorlib.dll', 'System.Runtime.dll', 'System.Collections.dll', 'System.IO.dll', 'System.IO.FileSystem.dll',
        'System.Security.Cryptography.dll', 'System.Text.Encoding.dll', 'System.Text.Encoding.Extensions.dll', 'netstandard.dll')
    $references = @($zip, [Newtonsoft.Json.Linq.JObject].Assembly.Location) + @($referenceFiles | ForEach-Object { Join-Path (Join-Path $PSHOME 'ref') $_ })
    $source = Join-Path $PSScriptRoot '../../src/game/SkylinesLink.Mod/Native/NativeSavePackage.cs'
    # PowerShell's Newtonsoft build targets an older System.Runtime reference facade.
    Add-Type -Path $source -ReferencedAssemblies $references -CompilerOptions '/nullable:enable','/nowarn:1701'
}
$length = 0L
if ($FingerprintOnly) {
    if (-not $PSBoundParameters.ContainsKey('DataOffset') -or -not $PSBoundParameters.ContainsKey('DataBytes')) {
        throw 'Fingerprint validation requires the expected native data offset and compressed byte count.'
    }
    $sha = [SkylinesLink.Mod.Native.NativeSavePackage]::ReadFingerprint(
        $package.FullName, $MetadataAssetId, $DataAssetId, $MaximumBytes, $DataOffset, $DataBytes, [ref]$length, $null)
    [pscustomobject]@{ metadataAssetId = $MetadataAssetId; dataAssetId = $DataAssetId; bytes = $length; sha256 = $sha } |
        ConvertTo-Json -Compress
    return
}
$preview = [SkylinesLink.Mod.Native.SavePreviewStatus]::Unverified
$sha = [SkylinesLink.Mod.Native.NativeSavePackage]::Verify(
    $package.FullName, $MetadataAssetId, $DataAssetId, $MaximumBytes, [ref]$length, [ref]$preview)
[pscustomobject]@{ metadataAssetId = $MetadataAssetId; dataAssetId = $DataAssetId; bytes = $length; sha256 = $sha
    preview = $preview.ToString().ToLowerInvariant() } |
    ConvertTo-Json -Compress
