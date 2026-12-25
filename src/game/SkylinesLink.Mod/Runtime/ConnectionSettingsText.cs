using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using SkylinesLink.Application.Operations;
using SkylinesLink.Infrastructure.Installation;
using SkylinesLink.Shared.Installation;

namespace SkylinesLink.Mod.Runtime
{
    internal enum LoadedModSource { Unknown, Local, ParadoxMods }

    // Display choices only; lifecycle and completion facts remain with their owners.
    internal enum ConnectionNotice
    {
        Starting, Applying, CheckingInstalled, InvalidProfile, ProfileLimit, CleanupIncomplete, Unavailable,
        ConfigurationFailed, ProfileApplied, ServiceRunning, EnvironmentBusy, PrepareCancelled,
        PrepareVerifiedIncomplete, PrepareDifferentCore, PrepareTimeout, PrepareFailed, PrepareInstallAccessDenied, PrepareInstallBusy,
        InstallationUnavailable, NotConfigured, Stopping, CheckingFiles,
        CheckingConnectionFiles, Preparing, FinishingPreparation, StoppingPreparation,
        PreferencesUnavailable, Stopped, ClientFieldsUnavailable, ConnectionDataUnavailable,
        ServiceStartFailed, ConnectionAccessDenied, CityNotLoaded, CityLoading, CoreChannelConflict, DuplicateModCopy
    }

    internal static class ConnectionSettingsText
    {
        internal static string Format(ConnectionNotice notice, string? localeId)
            => IsSimplifiedChinese(localeId) ? Chinese(notice) : English(notice);

        internal static ConnectionNotice StartupFailure(string? code, bool installationVerified, SetupInitializationResult? preparation)
        {
            if (code == "CLOSE_FAILED") return ConnectionNotice.CleanupIncomplete;
            if (code == "ENVIRONMENT_BUSY") return ConnectionNotice.EnvironmentBusy;
            if (code == "CORE_CHANNEL_CONFLICT") return ConnectionNotice.CoreChannelConflict;
            if (preparation != null && !preparation.Ready) return PreparationFailure(preparation);
            if (!installationVerified) return ConnectionNotice.InstallationUnavailable;
            return code switch
            {
                "CONFIGURATION_REQUIRED" => ConnectionNotice.NotConfigured,
                "PROFILE_LIMIT" => ConnectionNotice.ProfileLimit,
                "INITIALIZATION_ACCESS_DENIED" => ConnectionNotice.ConnectionAccessDenied,
                "ACTIVATION_FAILED" => ConnectionNotice.ServiceStartFailed,
                _ => ConnectionNotice.ConnectionDataUnavailable
            };
        }

        internal static string FormatStatus(ConnectionNotice notice, string? localeId, string? gameState, bool preferencesUnavailable,
            LoadedModSource source)
        {
            string text = Format(notice, localeId);
            if (notice is ConnectionNotice.ProfileApplied or ConnectionNotice.ServiceRunning)
            {
                if (gameState == "menu") text += "\n" + Format(ConnectionNotice.CityNotLoaded, localeId);
                else if (gameState == "loading") text += "\n" + Format(ConnectionNotice.CityLoading, localeId);
            }
            if (preferencesUnavailable) text += "\n" + Format(ConnectionNotice.PreferencesUnavailable, localeId);
            string channel = IsSimplifiedChinese(localeId) ? source switch
            {
                LoadedModSource.Local => "已加载模组来源为本机安装。",
                LoadedModSource.ParadoxMods => "已加载模组来自 Paradox Mods。",
                _ => "已加载模组的来源未确认。"
            } : source switch
            {
                LoadedModSource.Local => "The game loaded the mod from a local installation.",
                LoadedModSource.ParadoxMods => "The game loaded the mod from Paradox Mods.",
                _ => "The source of the loaded mod could not be verified."
            };
            return text + "\n" + channel;
        }

        internal static string ProfileAccess((GrantScope Scope, bool HttpAuthorized)? profile, string? localeId)
        {
            bool chinese = IsSimplifiedChinese(localeId);
            if (profile is not { } access)
                return chinese ? "所选连接尚未授权。" : "The selected profile has no access.";
            if (access.Scope == GrantScope.None)
                return chinese ? "所选连接的权限已撤销。要恢复访问，请选择游戏权限后应用。" :
                    "Access to this profile was revoked. Select and apply game permissions to restore access.";
            var permissions = new List<string>(3);
            if ((access.Scope & GrantScope.Read) != 0) permissions.Add(chinese ? "读取" : "read");
            if ((access.Scope & GrantScope.Write) != 0) permissions.Add(chinese ? "修改城市" : "edit the city");
            if ((access.Scope & GrantScope.Control) != 0) permissions.Add(chinese ? "控制游戏" : "control the game");
            return chinese
                ? $"所选连接当前允许{string.Join("、", permissions)}。本机 HTTP {(access.HttpAuthorized ? "已授权" : "未授权")}。"
                : $"The selected profile can {string.Join(", ", permissions)}. Local HTTP is {(access.HttpAuthorized ? "authorized" : "not authorized")}.";
        }

        // The caller selects this projection only for a completed, non-Ready result.
        // Readback facts precede timeout wording so a partial publication is not hidden.
        internal static ConnectionNotice PreparationFailure(SetupInitializationResult result)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (result.ProcessCause == "CANCELLED") return ConnectionNotice.PrepareCancelled;
            if (result.Installation == PreparedInstallationState.MatchesSource) return ConnectionNotice.PrepareVerifiedIncomplete;
            if (result.Installation == PreparedInstallationState.DifferentCore) return ConnectionNotice.PrepareDifferentCore;
            if (result.ProcessCause == "TIMEOUT" || result.ProcessCause == "OUTPUT_DRAIN_TIMEOUT") return ConnectionNotice.PrepareTimeout;
            if (result.ProcessCause == "CHILD_EXITED")
            {
                if (result.ExitCode == (uint)SetupInitializationExitCode.InstallAccessDenied) return ConnectionNotice.PrepareInstallAccessDenied;
                if (result.ExitCode == (uint)SetupInitializationExitCode.InstallLockBusy) return ConnectionNotice.PrepareInstallBusy;
            }
            return ConnectionNotice.PrepareFailed;
        }

        internal static string ClientFields(ClientLaunchConfiguration configuration, string? localeId)
        {
            if (configuration == null) throw new ArgumentNullException(nameof(configuration));
            string arguments = JsonConvert.SerializeObject(configuration.Arguments);
            return IsSimplifiedChinese(localeId)
                ? "字段使用当前填写的连接名称，实际权限见连接状态。\n传输方式: stdio\n启动程序: " + configuration.Command + "\n参数: " + arguments
                : "These fields use the entered profile name. Check saved permissions in Connection status.\nTransport: stdio\nCommand: " + configuration.Command + "\nArguments: " + arguments;
        }

        private static bool IsSimplifiedChinese(string? localeId)
            => string.Equals(localeId, "zh-HANS", StringComparison.OrdinalIgnoreCase);

        private static string English(ConnectionNotice notice) => notice switch
        {
            ConnectionNotice.Starting => "Connection is starting.",
            ConnectionNotice.Applying => "Applying connection settings.",
            ConnectionNotice.CheckingInstalled => "Checking the installed mod and connection.",
            ConnectionNotice.ProfileLimit => $"This environment already has {AuthorizationState.MaximumProfiles} profiles. Select an existing profile.",
            ConnectionNotice.InvalidProfile => "Use 1–64 English letters, digits, dots, dashes or underscores. The name cannot end with a dot.",
            ConnectionNotice.CleanupIncomplete => "The connection has not fully closed. Restart the game before reconnecting.",
            ConnectionNotice.Unavailable => "Connection is unavailable. Choose Reconnect to retry.",
            ConnectionNotice.ConfigurationFailed => "Connection settings did not finish applying. Choose Reconnect to check the saved permissions before applying changes again.",
            ConnectionNotice.ProfileApplied => "The last connection settings were saved.",
            ConnectionNotice.ServiceRunning => "Connection service is running. Client access uses saved profile permissions.",
            ConnectionNotice.EnvironmentBusy => "This connection is in use by another instance. Choose Reconnect after it closes.",
            ConnectionNotice.PrepareCancelled => "Connection preparation was cancelled. Choose Reconnect when you are ready.",
            ConnectionNotice.PrepareVerifiedIncomplete => "Preparation did not finish normally. The connection files were verified. Choose Reconnect to retry.",
            ConnectionNotice.PrepareDifferentCore => "The active mod installation changed during preparation. Check the enabled version and restart the game.",
            ConnectionNotice.CoreChannelConflict => "The Paradox Mods copy differs from the active Core. Check which copy is enabled and align the installation before restarting the game.",
            ConnectionNotice.DuplicateModCopy => "The game registered multiple SkylinesLink copies. Keep one copy enabled, then restart the game to connect.",
            ConnectionNotice.PrepareTimeout => "Connection preparation took too long. Check the installation, then choose Reconnect.",
            ConnectionNotice.PrepareFailed => "Connection preparation did not finish. Check the mod installation, then choose Reconnect.",
            ConnectionNotice.PrepareInstallAccessDenied => "Setup could not access your Windows account’s installation folder. Check the folder permissions and choose Reconnect.",
            ConnectionNotice.PrepareInstallBusy => "Another installation is in progress. Choose Reconnect after it finishes.",
            ConnectionNotice.InstallationUnavailable => "The connection files are unavailable or incompatible. Complete installation before connecting.",
            ConnectionNotice.NotConfigured => "Set up a connection profile here, then apply it.",
            ConnectionNotice.ConnectionDataUnavailable => "Connection data could not be opened. Keep the existing records and check them before retrying.",
            ConnectionNotice.ConnectionAccessDenied => "The private connection files could not be accessed. Keep the files and check their ownership and permissions under the Windows account used to set up this connection.",
            ConnectionNotice.ServiceStartFailed => "The local connection service could not start. Choose Reconnect to retry.",
            ConnectionNotice.CityNotLoaded => "No city is loaded.",
            ConnectionNotice.CityLoading => "The game is still loading.",
            ConnectionNotice.Stopping => "Connection is stopping.",
            ConnectionNotice.CheckingFiles => "Checking the mod files.",
            ConnectionNotice.CheckingConnectionFiles => "Checking the AI connection files.",
            ConnectionNotice.Preparing => "Preparing the AI connection.",
            ConnectionNotice.FinishingPreparation => "Finishing connection preparation.",
            ConnectionNotice.StoppingPreparation => "Preparation is still stopping. Wait before retrying.",
            ConnectionNotice.PreferencesUnavailable => "Saved preferences could not be loaded; the fields show defaults.",
            ConnectionNotice.Stopped => "Connection stopped.",
            ConnectionNotice.ClientFieldsUnavailable => "Enter a valid connection profile name above to show the client setup fields.",
            _ => "Connection status is unavailable."
        };

        private static string Chinese(ConnectionNotice notice) => notice switch
        {
            ConnectionNotice.Starting => "正在启动连接。",
            ConnectionNotice.Applying => "正在应用连接配置。",
            ConnectionNotice.CheckingInstalled => "正在检查模组安装和连接。",
            ConnectionNotice.ProfileLimit => $"当前环境已保存 {AuthorizationState.MaximumProfiles} 个连接档案，请选择已有档案。",
            ConnectionNotice.InvalidProfile => "连接名称需为 1–64 个英文字母、数字、点、短横线或下划线，且不能以点结尾。",
            ConnectionNotice.CleanupIncomplete => "连接尚未完全关闭，请重启游戏后再连接。",
            ConnectionNotice.Unavailable => "连接暂不可用，请点击“重新连接”重试。",
            ConnectionNotice.ConfigurationFailed => "连接配置未能完成。请点“重新连接”核对已保存的权限，再决定是否重新应用。",
            ConnectionNotice.ProfileApplied => "上次提交的连接设置已保存。",
            ConnectionNotice.ServiceRunning => "连接服务已启动，客户端按已保存的连接权限访问。",
            ConnectionNotice.EnvironmentBusy => "此连接正被另一个实例使用，请在其关闭后点击“重新连接”重试。",
            ConnectionNotice.PrepareCancelled => "连接准备已取消，需要重试时请点击“重新连接”。",
            ConnectionNotice.PrepareVerifiedIncomplete => "准备未正常完成，连接文件已通过核验。请点击“重新连接”重试。",
            ConnectionNotice.PrepareDifferentCore => "准备期间连接使用的模组安装发生了变化，请检查启用的版本后重启游戏。",
            ConnectionNotice.CoreChannelConflict => "Paradox Mods 副本与活动 Core 不一致。请检查启用的是哪份副本，使安装版本一致后再重启游戏。",
            ConnectionNotice.DuplicateModCopy => "游戏登记了多份天际互联。请只保留一份启用的副本，再重启游戏连接。",
            ConnectionNotice.PrepareTimeout => "连接准备耗时过长，请检查模组安装后点击“重新连接”重试。",
            ConnectionNotice.PrepareFailed => "连接准备未能完成，请检查模组安装后点击“重新连接”重试。",
            ConnectionNotice.PrepareInstallAccessDenied => "安装器无法访问当前 Windows 账号的安装目录。请检查目录权限，再点击“重新连接”。",
            ConnectionNotice.PrepareInstallBusy => "另一个安装操作正在进行。请等待它结束，再点击“重新连接”。",
            ConnectionNotice.InstallationUnavailable => "连接文件不可用或不兼容，请先完成安装。",
            ConnectionNotice.NotConfigured => "连接尚未配置，请填写连接名称后点击“应用连接配置”。",
            ConnectionNotice.ConnectionDataUnavailable => "无法打开连接资料。请保留原记录，检查后再重试。",
            ConnectionNotice.ConnectionAccessDenied => "无法访问私有连接文件。请保留现有文件，并使用配置此连接的 Windows 账号检查文件归属和权限。",
            ConnectionNotice.ServiceStartFailed => "本机连接服务未能启动，请点击“重新连接”重试。",
            ConnectionNotice.CityNotLoaded => "当前未加载城市。",
            ConnectionNotice.CityLoading => "游戏仍在加载。",
            ConnectionNotice.Stopping => "正在关闭连接。",
            ConnectionNotice.CheckingFiles => "正在检查模组文件。",
            ConnectionNotice.CheckingConnectionFiles => "正在核验 AI 连接文件。",
            ConnectionNotice.Preparing => "正在准备 AI 连接。",
            ConnectionNotice.FinishingPreparation => "连接准备正在收尾。",
            ConnectionNotice.StoppingPreparation => "连接准备尚未完全停止，请等待收尾完成后再重试。",
            ConnectionNotice.PreferencesUnavailable => "无法读取已保存的偏好设置，当前显示默认值。",
            ConnectionNotice.Stopped => "连接已停止。",
            ConnectionNotice.ClientFieldsUnavailable => "请先在上方填写有效的连接名称，再查看客户端接入字段。",
            _ => "暂时无法获取连接状态。"
        };
    }
}
