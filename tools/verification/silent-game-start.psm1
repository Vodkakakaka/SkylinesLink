function Get-SkylinesLinkSteamInstallation {
    $game = Get-ItemPropertyValue -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 949230' -Name InstallLocation -ErrorAction Stop
    $steam = Get-ItemPropertyValue -LiteralPath 'HKCU:\Software\Valve\Steam' -Name SteamExe -ErrorAction Stop
    if (![IO.Path]::IsPathFullyQualified($game) -or ![IO.Path]::IsPathFullyQualified($steam) -or
        [IO.Path]::GetFileName($steam) -ine 'Steam.exe') {
        throw 'The registered Cities2 and Steam installation paths are invalid.'
    }
    $game = [IO.Path]::GetFullPath($game)
    $steam = [IO.Path]::GetFullPath($steam)
    $executable = Join-Path $game 'Cities2.exe'
    if (!(Test-Path -LiteralPath $executable -PathType Leaf) -or !(Test-Path -LiteralPath $steam -PathType Leaf)) {
        throw 'The registered Cities2 or Steam executable is unavailable.'
    }
    [pscustomobject]@{ GameDirectory = $game; GameExecutable = $executable; SteamExecutable = $steam }
}

function New-SkylinesLinkSilentGameStartInfo {
    param(
        [Parameter(Mandatory)][string]$GameExecutable,
        [Parameter(Mandatory)][string]$SteamExecutable,
        [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{32}$')][string]$RunId
    )

    # The caller owns the prepared request, its launch lock and process lifetime.
    if (!$IsWindows -or [Environment]::Version.Major -lt 8) {
        throw 'Silent start requires Windows and PowerShell running on .NET 8 or later.'
    }
    if (![IO.Path]::IsPathFullyQualified($GameExecutable) -or
        ![IO.Path]::IsPathFullyQualified($SteamExecutable) -or
        [IO.Path]::GetFileName($GameExecutable) -ine 'Cities2.exe' -or
        [IO.Path]::GetFileName($SteamExecutable) -ine 'Steam.exe') {
        throw 'The silent start requires the reviewed Cities2 and Steam executables.'
    }

    $game = [IO.Path]::GetFullPath($GameExecutable)
    $steam = [IO.Path]::GetFullPath($SteamExecutable)
    $gameDirectory = [IO.Path]::GetDirectoryName($game)
    $steamDirectory = [IO.Path]::GetDirectoryName($steam)
    $start = [Diagnostics.ProcessStartInfo]::new($game)
    $start.WorkingDirectory = $gameDirectory
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $start.ArgumentList.Add("--skylineslink-dev-probe=$RunId")
    $start.ArgumentList.Add('--noSplash')

    $start.Environment.Clear()
    $allowed = @('ALLUSERSPROFILE','APPDATA','CommonProgramFiles','CommonProgramFiles(x86)','CommonProgramW6432',
        'HOMEDRIVE','HOMEPATH','LOCALAPPDATA','NUMBER_OF_PROCESSORS','OS','PATHEXT','PROCESSOR_ARCHITECTURE',
        'PROCESSOR_IDENTIFIER','PROCESSOR_LEVEL','PROCESSOR_REVISION','ProgramData','ProgramFiles','ProgramFiles(x86)',
        'ProgramW6432','PUBLIC','SystemDrive','SystemRoot','TEMP','TMP','USERDOMAIN','USERNAME','USERPROFILE','windir')
    foreach ($name in $allowed) {
        $value = [Environment]::GetEnvironmentVariable($name, [EnvironmentVariableTarget]::Process)
        if (![string]::IsNullOrWhiteSpace($value)) { $start.Environment[$name] = $value }
    }
    foreach ($name in @('SystemRoot','USERPROFILE','LOCALAPPDATA','APPDATA','TEMP','TMP')) {
        if (!$start.Environment.ContainsKey($name)) { throw 'Required OS environment variable absent.' }
    }
    $windows = $start.Environment['SystemRoot']
    $start.Environment['PATH'] = @($gameDirectory, $steamDirectory, (Join-Path $windows 'System32'),
        $windows, (Join-Path $windows 'System32/Wbem')) -join ';'
    $start.Environment['SteamAppId'] = '949230'
    $start.Environment['SteamGameId'] = '949230'
    $start
}

Export-ModuleMember -Function Get-SkylinesLinkSteamInstallation, New-SkylinesLinkSilentGameStartInfo
