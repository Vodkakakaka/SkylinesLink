using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using Colossal;

namespace SkylinesLink.Mod.Settings
{
    /// <summary>只持已生成的文案键和值，不保留设置对象或连接回调。</summary>
    public sealed class ConnectionLocaleSource : IDictionarySource
    {
        private static readonly IReadOnlyDictionary<string, string> Empty =
            new ReadOnlyDictionary<string, string>(new Dictionary<string, string>());
        private IReadOnlyDictionary<string, string> entries;

        private ConnectionLocaleSource(string localeId, Dictionary<string, string> entries)
        {
            LocaleId = localeId;
            this.entries = new ReadOnlyDictionary<string, string>(entries);
        }

        public string LocaleId { get; }

        public static IReadOnlyList<ConnectionLocaleSource> Create(ConnectionSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            return new[]
            {
                new ConnectionLocaleSource("en-US", new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [settings.GetSettingsLocaleID()] = "SkylinesLink",
                    [settings.GetOptionTabLocaleID(ConnectionSettings.TabName)] = "Connection",
                    [settings.GetOptionGroupLocaleID(ConnectionSettings.GroupName)] = "Connection",
                    [settings.GetOptionLabelLocaleID(nameof(ConnectionSettings.LoadedVersion))] = "Loaded mod version",
                    [settings.GetOptionDescLocaleID(nameof(ConnectionSettings.LoadedVersion))] = "The mod version loaded by this game session. Installation and connection status are shown separately.",
                    [settings.GetOptionLabelLocaleID(nameof(ConnectionSettings.Profile))] = "Connection profile",
                    [settings.GetOptionDescLocaleID(nameof(ConnectionSettings.Profile))] = "Use the same profile name in your AI client. Apply the settings to make changes effective.",
                    [settings.GetOptionLabelLocaleID(nameof(ConnectionSettings.GameAccess))] = "Game permissions",
                    [settings.GetOptionDescLocaleID(nameof(ConnectionSettings.GameAccess))] = "New profiles start read-only. Revoking access also disables HTTP. To restore access, explicitly select Read only or Game control.",
                    [settings.GetEnumValueLocaleID(GameAccessChange.KeepExisting)] = "Keep current permissions",
                    [settings.GetEnumValueLocaleID(GameAccessChange.ReadOnly)] = "Read only",
                    [settings.GetEnumValueLocaleID(GameAccessChange.Control)] = "Game control and city changes",
                    [settings.GetEnumValueLocaleID(GameAccessChange.Revoke)] = "Revoke all access",
                    [settings.GetOptionLabelLocaleID(nameof(ConnectionSettings.LocalHttp))] = "Local HTTP access",
                    [settings.GetOptionDescLocaleID(nameof(ConnectionSettings.LocalHttp))] = "Apply the change for this profile. Set the same local port in the Launcher and the client URL. If the port is in use, choose another port in both places.",
                    [settings.GetEnumValueLocaleID(LocalHttpChange.KeepExisting)] = "Keep current access",
                    [settings.GetEnumValueLocaleID(LocalHttpChange.Enable)] = "Enable",
                    [settings.GetEnumValueLocaleID(LocalHttpChange.Disable)] = "Disable",
                    [settings.GetOptionLabelLocaleID(nameof(ConnectionSettings.ApplyConnection))] = "Apply connection settings",
                    [settings.GetOptionDescLocaleID(nameof(ConnectionSettings.ApplyConnection))] = "Apply the selected profile name and permissions.",
                    [settings.GetOptionLabelLocaleID(nameof(ConnectionSettings.RetryConnection))] = "Reconnect",
                    [settings.GetOptionDescLocaleID(nameof(ConnectionSettings.RetryConnection))] = "Use the saved permissions. Leave any edits on this page unapplied.",
                    [settings.GetOptionLabelLocaleID(nameof(ConnectionSettings.Status))] = "Connection status",
                    [settings.GetOptionDescLocaleID(nameof(ConnectionSettings.Status))] = "Current connection state and any issue that needs attention.",
                    [settings.GetOptionLabelLocaleID(nameof(ConnectionSettings.AIClientConnection))] = "AI client setup for the selected profile",
                    [settings.GetOptionDescLocaleID(nameof(ConnectionSettings.AIClientConnection))] = "Use these fields for a local stdio MCP connection. Check the profile's current permissions in Connection status."
                }),
                new ConnectionLocaleSource("zh-HANS", new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [settings.GetSettingsLocaleID()] = "天际互联 · SkylinesLink",
                    [settings.GetOptionTabLocaleID(ConnectionSettings.TabName)] = "连接",
                    [settings.GetOptionGroupLocaleID(ConnectionSettings.GroupName)] = "连接",
                    [settings.GetOptionLabelLocaleID(nameof(ConnectionSettings.LoadedVersion))] = "已加载模组版本",
                    [settings.GetOptionDescLocaleID(nameof(ConnectionSettings.LoadedVersion))] = "当前游戏会话实际加载的模组版本。安装和连接状态另行显示。",
                    [settings.GetOptionLabelLocaleID(nameof(ConnectionSettings.Profile))] = "连接名称",
                    [settings.GetOptionDescLocaleID(nameof(ConnectionSettings.Profile))] = "在 AI 客户端中使用同一连接名称。点击“应用连接配置”后生效。",
                    [settings.GetOptionLabelLocaleID(nameof(ConnectionSettings.GameAccess))] = "游戏权限",
                    [settings.GetOptionDescLocaleID(nameof(ConnectionSettings.GameAccess))] = "新连接默认只读。撤销权限会同时关闭本机 HTTP。要恢复访问，请明确选择只读或控制权限。",
                    [settings.GetEnumValueLocaleID(GameAccessChange.KeepExisting)] = "保留现有权限",
                    [settings.GetEnumValueLocaleID(GameAccessChange.ReadOnly)] = "只读",
                    [settings.GetEnumValueLocaleID(GameAccessChange.Control)] = "控制游戏和修改城市",
                    [settings.GetEnumValueLocaleID(GameAccessChange.Revoke)] = "撤销全部权限",
                    [settings.GetOptionLabelLocaleID(nameof(ConnectionSettings.LocalHttp))] = "本机 HTTP 访问",
                    [settings.GetOptionDescLocaleID(nameof(ConnectionSettings.LocalHttp))] = "应用当前连接的授权变更。启动器和客户端地址须使用同一本机端口。端口被占用时，两处一起换成可用端口。",
                    [settings.GetEnumValueLocaleID(LocalHttpChange.KeepExisting)] = "保留当前授权",
                    [settings.GetEnumValueLocaleID(LocalHttpChange.Enable)] = "启用",
                    [settings.GetEnumValueLocaleID(LocalHttpChange.Disable)] = "停用",
                    [settings.GetOptionLabelLocaleID(nameof(ConnectionSettings.ApplyConnection))] = "应用连接配置",
                    [settings.GetOptionDescLocaleID(nameof(ConnectionSettings.ApplyConnection))] = "应用当前填写的连接名称和权限。",
                    [settings.GetOptionLabelLocaleID(nameof(ConnectionSettings.RetryConnection))] = "重新连接",
                    [settings.GetOptionDescLocaleID(nameof(ConnectionSettings.RetryConnection))] = "使用已保存的权限重连，保留本页尚未应用的更改。",
                    [settings.GetOptionLabelLocaleID(nameof(ConnectionSettings.Status))] = "连接状态",
                    [settings.GetOptionDescLocaleID(nameof(ConnectionSettings.Status))] = "当前连接状态，以及需要处理的问题。",
                    [settings.GetOptionLabelLocaleID(nameof(ConnectionSettings.AIClientConnection))] = "所选连接的 AI 客户端配置",
                    [settings.GetOptionDescLocaleID(nameof(ConnectionSettings.AIClientConnection))] = "用这些字段建立本地 stdio MCP 连接。实际权限见连接状态。"
                })
            };
        }

        public IEnumerable<KeyValuePair<string, string>> ReadEntries(IList<IDictionaryEntryError> errors, Dictionary<string, int> indexCounts)
            => Volatile.Read(ref entries);

        // Native language reload calls Unload and then reads this source again.
        // In-memory text owns no locale assets to release; stopping is explicit.
        public void Unload() { }

        public void Deactivate() => Interlocked.Exchange(ref entries, Empty);
    }
}
