using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Operations;
using SkylinesLink.Infrastructure.Installation;
using SkylinesLink.Mod.Runtime;
using SkylinesLink.Shared.Installation;

namespace SkylinesLink.RuntimeProbe
{
    internal static class ConnectionSettingsPresentationTests
    {
        internal static int Run()
        {
            Program.Stage = "connection view languages and client stdio fields";
            int checks = 0;
            string environment = "probe-ui-" + Guid.NewGuid().ToString("N").Substring(0, 20);
            var configuration = ClientLaunchConfiguration.Create(environment.ToUpperInvariant(), "Local.With_Id");
            string root = Path.GetDirectoryName(Path.GetDirectoryName(configuration.Command))!;
            Program.Assert(!Directory.Exists(root), "client field fixture environment starts absent"); checks++;
            Program.Assert(configuration.Command == Path.Combine(root, "launcher", "SkylinesLink.Launcher.exe") &&
                configuration.Arguments.SequenceEqual(new[] { "--environment", environment, "--profile", "Local.With_Id" }),
                "client fields follow the actual fixed launcher and argv contract, with canonical environment and exact profile identity"); checks++;
            bool immutable = false;
            try { ((IList<string>)configuration.Arguments)[3] = "other"; }
            catch (NotSupportedException) { immutable = true; }
            Program.Assert(immutable, "a view consumer cannot change the profile behind a created client configuration"); checks++;
            foreach (string locale in new[] { "en-US", "zh-HANS" })
            {
                string text = ConnectionSettingsText.ClientFields(configuration, locale);
                string[] lines = text.Split('\n');
                Program.Assert(lines.Length == 4 && lines[0].Length > 0 && lines[1].EndsWith("stdio", StringComparison.Ordinal) &&
                    lines[2].Substring(lines[2].IndexOf(':') + 2) == configuration.Command &&
                    JArray.Parse(lines[3].Substring(lines[3].IndexOf(':') + 2)).Select(value => (string)value!).SequenceEqual(configuration.Arguments),
                    "each language presents a draft warning, unchanged executable field and JSON argv rather than a shell command"); checks++;
            }
            Program.Assert(!Directory.Exists(root), "view creation and formatting create no environment, authorization or installation"); checks++;
            foreach (var invalid in new[] { (Environment: "default", Profile: "a b"), (Environment: "default", Profile: "a."),
                (Environment: "default", Profile: "--profile\""), (Environment: "default.", Profile: "local") })
            {
                bool rejected = false;
                try { ClientLaunchConfiguration.Create(invalid.Environment, invalid.Profile); }
                catch (ArgumentException) { rejected = true; }
                Program.Assert(rejected, "invalid draft identifiers do not produce client setup fields"); checks++;
            }

            string english = ConnectionSettingsText.Format(ConnectionNotice.ServiceRunning, "en-US");
            string chinese = ConnectionSettingsText.Format(ConnectionNotice.ServiceRunning, "zh-HANS");
            Program.Assert(english != chinese && chinese.Any(character => character >= '\u4e00' && character <= '\u9fff') &&
                ConnectionSettingsText.Format(ConnectionNotice.ServiceRunning, "fr-FR") == english &&
                ConnectionSettingsText.Format(ConnectionNotice.ServiceRunning, "ZH-hans") == chinese,
                "the same service fact follows the chosen supported language and uses English fallback"); checks++;
            Program.Assert(ConnectionSettingsText.ProfileAccess(null, "zh-HANS") == "所选连接尚未授权。" &&
                ConnectionSettingsText.ProfileAccess((GrantScope.None, false), "zh-HANS").Contains("已撤销") &&
                ConnectionSettingsText.ProfileAccess((GrantScope.Read, false), "zh-HANS") == "所选连接当前允许读取。本机 HTTP 未授权。",
                "missing, revoked and read-only profiles have separate current access descriptions"); checks++;
            Program.Assert(ConnectionSettingsText.ProfileAccess((GrantScope.Read | GrantScope.Control, true), "en-US") ==
                "The selected profile can read, control the game. Local HTTP is authorized.",
                "the view renders partial permissions and HTTP authorization from the grant"); checks++;
            Program.Assert(ConnectionSettingsText.PreparationFailure(new SetupInitializationResult("CHILD_EXITED", 37, PreparedInstallationState.MatchesSource)) ==
                ConnectionNotice.PrepareVerifiedIncomplete &&
                ConnectionSettingsText.PreparationFailure(new SetupInitializationResult("TIMEOUT", null, PreparedInstallationState.DifferentCore)) ==
                ConnectionNotice.PrepareDifferentCore &&
                ConnectionSettingsText.PreparationFailure(new SetupInitializationResult("CANCELLED", null, PreparedInstallationState.MatchesSource)) ==
                ConnectionNotice.PrepareCancelled,
                "localized failure projection preserves publication facts and explicit cancellation instead of suggesting universal reinstall"); checks++;
            Program.Assert(ConnectionSettingsText.PreparationFailure(new SetupInitializationResult("CHILD_EXITED",
                (uint)SetupInitializationExitCode.InstallAccessDenied, PreparedInstallationState.Unavailable)) == ConnectionNotice.PrepareInstallAccessDenied &&
                ConnectionSettingsText.PreparationFailure(new SetupInitializationResult("CHILD_EXITED",
                    (uint)SetupInitializationExitCode.InstallLockBusy, PreparedInstallationState.Unavailable)) == ConnectionNotice.PrepareInstallBusy &&
                ConnectionSettingsText.PreparationFailure(new SetupInitializationResult("CHILD_EXITED",
                    (uint)SetupInitializationExitCode.InstallLockBusy, PreparedInstallationState.MatchesSource)) == ConnectionNotice.PrepareVerifiedIncomplete,
                "the settings distinguish the two Setup failures and preserve a separately verified installation"); checks++;
            Program.Assert(ConnectionSettingsText.StartupFailure("CONFIGURATION_REQUIRED", true, null) == ConnectionNotice.NotConfigured &&
                ConnectionSettingsText.StartupFailure("INITIALIZATION_FAILED", true, null) == ConnectionNotice.ConnectionDataUnavailable &&
                ConnectionSettingsText.StartupFailure("INITIALIZATION_ACCESS_DENIED", true, null) == ConnectionNotice.ConnectionAccessDenied &&
                ConnectionSettingsText.StartupFailure("INITIALIZATION_ACCESS_DENIED", false, null) == ConnectionNotice.InstallationUnavailable &&
                ConnectionSettingsText.StartupFailure("INITIALIZATION_FAILED", false, null) == ConnectionNotice.InstallationUnavailable &&
                ConnectionSettingsText.StartupFailure("ACTIVATION_FAILED", true, null) == ConnectionNotice.ServiceStartFailed &&
                ConnectionSettingsText.StartupFailure("ENVIRONMENT_BUSY", true, null) == ConnectionNotice.EnvironmentBusy &&
                ConnectionSettingsText.StartupFailure("CORE_CHANNEL_CONFLICT", false, null) == ConnectionNotice.CoreChannelConflict,
                "setup, existing data, installation, service activation and an in-use connection have distinct guidance"); checks++;
            foreach (string locale in new[] { "en-US", "zh-HANS" })
            {
                string running = ConnectionSettingsText.Format(ConnectionNotice.ServiceRunning, locale);
                string applied = ConnectionSettingsText.Format(ConnectionNotice.ProfileApplied, locale);
                Program.Assert(ConnectionSettingsText.Format(ConnectionNotice.PrepareInstallAccessDenied, locale) !=
                    ConnectionSettingsText.Format(ConnectionNotice.PrepareInstallBusy, locale) &&
                    ConnectionSettingsText.Format(ConnectionNotice.PrepareInstallBusy, locale) != ConnectionSettingsText.Format(ConnectionNotice.Unavailable, locale),
                    "both languages provide distinct messages for installation recovery"); checks++;
                string local = locale == "zh-HANS" ? "已加载模组来源为本机安装。" : "The game loaded the mod from a local installation.";
                string market = locale == "zh-HANS" ? "已加载模组来自 Paradox Mods。" : "The game loaded the mod from Paradox Mods.";
                string unknown = locale == "zh-HANS" ? "已加载模组的来源未确认。" : "The source of the loaded mod could not be verified.";
                Program.Assert(ConnectionSettingsText.FormatStatus(ConnectionNotice.ServiceRunning, locale, "menu", false, LoadedModSource.Local) ==
                    running + "\n" + ConnectionSettingsText.Format(ConnectionNotice.CityNotLoaded, locale) + "\n" + local &&
                    ConnectionSettingsText.FormatStatus(ConnectionNotice.ProfileApplied, locale, "loading", false, LoadedModSource.ParadoxMods) ==
                    applied + "\n" + ConnectionSettingsText.Format(ConnectionNotice.CityLoading, locale) + "\n" + market &&
                    ConnectionSettingsText.FormatStatus(ConnectionNotice.ServiceRunning, locale, "ready", false, LoadedModSource.Unknown) ==
                    running + "\n" + unknown &&
                    ConnectionSettingsText.FormatStatus(ConnectionNotice.NotConfigured, locale, "menu", false, LoadedModSource.Local) ==
                    ConnectionSettingsText.Format(ConnectionNotice.NotConfigured, locale) + "\n" + local,
                    "the observed source is separate from city availability and connection setup"); checks++;
            }
            return checks;
        }
    }
}
