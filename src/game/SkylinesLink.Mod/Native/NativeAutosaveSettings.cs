using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Colossal;
using Colossal.IO.AssetDatabase;
using Colossal.Json;
using Game.Settings;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using SkylinesLink.Application.Simulation;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeAutosaveSettings
    {
        private const string Category = "General Settings";
        private const int MaximumSettingsCharacters = 65536;

        internal static AutosaveSettingsCapture? Capture(WorldContextSnapshot scope)
        {
            var general = NativeMenuBindings.ReadyManager(scope)?.settings?.general;
            if (general == null) return null;
            var intervals = Enum.GetValues(typeof(GeneralSettings.AutoSaveInterval))
                .Cast<GeneralSettings.AutoSaveInterval>().Select(value => (long)value).ToList();
            var counts = Enum.GetValues(typeof(GeneralSettings.AutoSaveCount))
                .Cast<GeneralSettings.AutoSaveCount>().Select(value => (long)value).ToList();
            return new AutosaveSettingsCapture(scope, Read(general), intervals, counts);
        }

        internal static async Task<AutosaveSettingsFinished> ApplyAsync(string operationId, WorldContextSnapshot scope,
            AutosaveSettingsChangeTarget target, Action<Action> applyIfCurrent)
        {
            var desired = target.Desired;
            var interval = (GeneralSettings.AutoSaveInterval)desired.IntervalSeconds;
            var count = (GeneralSettings.AutoSaveCount)desired.RetentionCount;
            if (!Enum.IsDefined(typeof(GeneralSettings.AutoSaveInterval), interval) ||
                !Enum.IsDefined(typeof(GeneralSettings.AutoSaveCount), count))
                return Reject("SETTINGS_VALUE_UNSUPPORTED");

            ILocalAssetDatabase? destination = null;
            Hash128 settingId = default;
            AutosaveSettingsValues? applied = null;
            bool invoked = false;
            Task? saving = null;
            try
            {
                // Applying GeneralSettings can synchronously prune old autosaves.
                // Keep that mutation in the same queue as native saves and loads.
                var rejected = await NativeSaveLoadQueue.RunAsync(
                    () => Task.FromResult(ApplyInQueue()),
                    failed => Reject(failed ? "SETTINGS_QUEUE_UNAVAILABLE" : "SETTINGS_QUEUE_BUSY")).ConfigureAwait(false);
                if (rejected != null) return rejected;
                await (saving ?? throw new InvalidOperationException("The native settings queue did not return a task.")).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return new AutosaveSettingsFinished(operationId,
                    applied.HasValue ? SubmissionKnowledge.Submitted : invoked ? SubmissionKnowledge.Unknown : SubmissionKnowledge.NotSubmitted,
                    "SETTINGS_COMMIT_UNCONFIRMED", applied);
            }

            AutosaveSettingsValues? persisted;
            try
            {
                persisted = await Task.Run(() =>
                {
                    using var stream = destination!.GetReadStream(settingId);
                    return ReadPersisted(stream);
                }).ConfigureAwait(false);
            }
            catch (Exception) { persisted = null; }

            return new AutosaveSettingsFinished(operationId, SubmissionKnowledge.Submitted, persisted.HasValue && persisted.Value.Equals(desired)
                ? "SETTINGS_VERIFIED" : "SETTINGS_PERSISTENCE_UNCONFIRMED", applied, persisted);

            AutosaveSettingsFinished Reject(string reason) =>
                new AutosaveSettingsFinished(operationId, SubmissionKnowledge.NotSubmitted, reason);

            AutosaveSettingsFinished? ApplyInQueue()
            {
                var general = NativeMenuBindings.ReadyManager(scope)?.settings?.general;
                if (general == null) return Reject("SETTINGS_CONTEXT_CHANGED");
                var global = AssetDatabase.global;
                var user = AssetDatabase.user;
                if (global == null || user?.dataSource is not FileSystemDataSource files || files.isRemoteStorageSource)
                    return Reject("SETTINGS_SOURCE_UNAVAILABLE");
                try { settingId = FindSaveTarget(global, user, general); }
                catch (Exception) { return Reject("SETTINGS_SOURCE_UNAVAILABLE"); }
                if (!settingId.isValid) return Reject("SETTINGS_SOURCE_UNAVAILABLE");
                if (!Read(general).Equals(target.Expected)) return Reject("SETTINGS_VALUES_CHANGED");
                destination = user;
                applyIfCurrent(() =>
                {
                    invoked = true;
                    general.autoSave = desired.Enabled;
                    general.autoSaveInterval = interval;
                    general.autoSaveCount = count;
                    // ApplyAndSave is async void. Observe the two SDK steps separately.
                    general.Apply();
                    applied = Read(general);
                    if (applied.Value.Equals(desired)) saving = global.SaveSpecificSetting(nameof(GeneralSettings));
                });
                if (!invoked) return Reject("SETTINGS_COMMIT_GUARD_REJECTED");
                if (applied.HasValue && applied.Value.Equals(desired)) return null;
                return new AutosaveSettingsFinished(operationId, SubmissionKnowledge.Submitted, "SETTINGS_APPLIED_VALUES_DIFFER", applied);
            }
        }

        private static Hash128 FindSaveTarget(AssetDatabase global, ILocalAssetDatabase user, GeneralSettings general)
        {
            // Match SaveSpecificSetting's selection and require it to resolve to the live user setting.
            var target = Hash128.Empty;
            foreach (var asset in global.GetAssets<SettingAsset>())
            {
                var fragment = asset.FirstOrDefault(item => item.asset.database is ILocalAssetDatabase local && local.canWriteSettings);
                if (fragment?.source?.GetType().Name != nameof(GeneralSettings)) continue;
                if (target.isValid || asset.name != Category || !ReferenceEquals(fragment.source, general) ||
                    !ReferenceEquals(fragment.asset.database, user) || !fragment.guid.isValid || string.IsNullOrEmpty(fragment.meta.path))
                    return Hash128.Empty;
                target = fragment.guid;
            }
            return target;
        }

        private static AutosaveSettingsValues Read(GeneralSettings general) =>
            new AutosaveSettingsValues(general.autoSave, (int)general.autoSaveInterval, (int)general.autoSaveCount);

        internal static AutosaveSettingsValues? ReadPersisted(Stream stream)
        {
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: true);
            var buffer = new char[MaximumSettingsCharacters + 1];
            int length = reader.ReadBlock(buffer, 0, buffer.Length);
            if (length > MaximumSettingsCharacters) return null;
            var content = new string(buffer, 0, length);
            var blocks = new COCParser().Parse(content, out var errors);
            if (errors.Count != 0 || !blocks.TryGetValue(Category, out var section)) return null;
            var json = JSON.Load(content.Substring(section.startIndex, section.length));

            var enabled = json.TryGet(nameof(GeneralSettings.autoSave));
            var interval = json.TryGet(nameof(GeneralSettings.autoSaveInterval));
            var count = json.TryGet(nameof(GeneralSettings.autoSaveCount));
            if (enabled is not ProxyBoolean ||
                !TryEnum(interval, out GeneralSettings.AutoSaveInterval intervalValue) ||
                !TryEnum(count, out GeneralSettings.AutoSaveCount countValue)) return null;
            return new AutosaveSettingsValues((bool)enabled, (int)intervalValue, (int)countValue);
        }

        private static bool TryEnum<T>(Variant? value, out T result) where T : struct, Enum
        {
            result = default;
            return (value is ProxyString || value is ProxyNumber) &&
                Enum.TryParse(value.ToString(CultureInfo.InvariantCulture), out result) &&
                Enum.IsDefined(typeof(T), result);
        }
    }
}
