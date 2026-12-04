param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [switch]$IntegrationProbe
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '../../src/game/SkylinesLink.Mod/SkylinesLink.Mod.csproj'
$previousRollForward = $env:DOTNET_ROLL_FORWARD
try {
    # 官方后处理器目标为 net6.0。只为本次构建允许使用现有较新稳定运行时，
    # 实际后处理失败仍按原退出码失败，不修改工具文件或机器级运行策略。
    $env:DOTNET_ROLL_FORWARD = 'Major'
    $buildArguments = @('build', $project, '--configuration', $Configuration, '--nologo')
    # 官方 props 仍读取 User 层；把本次实际环境按其公开属性传入，
    # 支持 Machine 管理和进程覆盖，不改官方文件或持久环境变量。
    $toolchainProperties = [ordered]@{
        SkylinesLinkGameToolchain = 'CSII_TOOLPATH'
        ManagedPath = 'CSII_MANAGEDPATH'
        UserDataPath = 'CSII_USERDATAPATH'
        LocalModsPath = 'CSII_LOCALMODSPATH'
        UnityModProjectPath = 'CSII_UNITYMODPROJECTPATH'
        ModPostProcessorPath = 'CSII_MODPOSTPROCESSORPATH'
        ModPublisherPath = 'CSII_MODPUBLISHERPATH'
        EntitiesVersion = 'CSII_ENTITIESVERSION'
        AssemblySearchPathsEnv = 'CSII_ASSEMBLYSEARCHPATH'
        MSCORLIBPath = 'CSII_MSCORLIBPATH'
    }
    foreach ($entry in $toolchainProperties.GetEnumerator()) {
        $value = [Environment]::GetEnvironmentVariable($entry.Value, 'Process')
        if ([string]::IsNullOrEmpty($value)) { $value = [Environment]::GetEnvironmentVariable($entry.Value, 'Machine') }
        if ([string]::IsNullOrEmpty($value)) { $value = [Environment]::GetEnvironmentVariable($entry.Value, 'User') }
        if ([string]::IsNullOrEmpty($value)) { continue }
        # MSBuild 的属性分隔符和保留字符按 %XX 表达为原值。
        $escaped = [regex]::Replace($value, '[%$@();,?*'']', {
            param($match)
            '%' + ([int][char]$match.Value).ToString('X2')
        })
        $buildArguments += '-property:' + $entry.Key + '=' + $escaped
    }
    if ($IntegrationProbe) { $buildArguments += '-p:SkylinesLinkIntegrationProbe=true' }
    & dotnet @buildArguments
    $buildExitCode = $LASTEXITCODE
} finally {
    $env:DOTNET_ROLL_FORWARD = $previousRollForward
}
exit $buildExitCode
