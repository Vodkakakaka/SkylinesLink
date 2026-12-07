using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Colossal.Core;
using Colossal.UI.Binding;
using Game;
using Game.SceneFlow;
using Game.UI;
using Game.UI.InGame;
using Game.UI.Menu;
using SkylinesLink.Application.Context;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeMenuBindings
    {
        // Quick Save reads this selector. The stock SDK has no setter.
        private static readonly FieldInfo? QuickSaveStorage = typeof(MenuUISystem).GetField("m_LastSelectedCloudTarget",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);

        internal static GameManager? ReadyManager(WorldContextSnapshot scope)
        {
            if (!MainThreadDispatcher.isMainThread) return null;
            var manager = GameManager.instance;
            if (manager == null || !IsWorldReady(manager)) return null;
            return scope.State switch
            {
                "menu" when manager.gameMode == GameMode.MainMenu => manager,
                "ready" when manager.gameMode == GameMode.Game => manager,
                _ => null
            };
        }

        // A fatal startup error can leave the phase at WorldReady with the world loop disabled.
        internal static bool IsWorldReady(GameManager manager) =>
            manager.state == GameManager.State.WorldReady && manager.shouldUpdateWorld && !manager.isGameLoading;

        internal static string? ReadCityMutationContext(UpdateSystem update, WorldContextSnapshot scope,
            out World world, out GameManager manager)
        {
            world = update.World;
            manager = ReadyManager(scope)!;
            if (manager == null || world is not { IsCreated: true } || !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update))
                return "CONTEXT_UNAVAILABLE";
            if (world.GetExistingSystemManaged<GameScreenUISystem>()?.activeScreen != GameScreenUISystem.GameScreen.Main ||
                manager.userInterface?.overlayBindings?.currentlyActiveScreen != OverlayScreen.None)
                return "UI_BARRIER";
            return Colossal.TaskManager.instance.Complete(SaveHelpers.kSaveLoadTaskName).IsCompleted ? null : "SAVE_LOAD_BUSY";
        }

        internal static ValueBinding<T>? Find<T>(GameManager manager, string name) =>
            manager.userInterface?.bindings.bindings.OfType<ValueBinding<T>>()
                .SingleOrDefault(binding => binding.group == "menu" && binding.name == name);

        internal static ValueBinding<string?>? FindQuickSaveName(GameManager manager) =>
            QuickSaveStorage?.FieldType == typeof(string) ? Find<string?>(manager, "lastSaveName") : null;

        internal static void SetQuickSaveTarget(MenuUISystem menu, ValueBinding<string?> nameBinding, string? name, string? storage,
            Action<string>? report, string failureReason)
        {
            try
            {
                QuickSaveStorage!.SetValue(menu, storage);
                nameBinding.Update(name);
            }
            catch (Exception)
            {
                // The binding can fail to publish after setting its value. The native save or load evidence is independent.
                try { report?.Invoke(failureReason); }
                catch (Exception) { }
            }
        }

        internal static string? FormatSaveModifiedTime(DateTime nativeTime) =>
            nativeTime == default ? null : nativeTime.ToString("O", CultureInfo.InvariantCulture);

        internal static string? DisplayText(string? text)
        {
            if (text == null || text.Length == 0) return null;
            int end = 0;
            for (int scalars = 0; end < text.Length && scalars < 128; scalars++)
            {
                char value = text[end++];
                if (char.IsHighSurrogate(value))
                {
                    if (end == text.Length || !char.IsLowSurrogate(text[end++])) return null;
                }
                else if (char.IsLowSurrogate(value)) return null;
            }
            return end == text.Length ? text : text.Substring(0, end);
        }
    }
}
