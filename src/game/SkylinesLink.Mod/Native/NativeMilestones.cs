using System;
using System.Reflection;
using Colossal;
using Colossal.UI.Binding;
using Game;
using Game.City;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Simulation;
using Game.UI.InGame;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using SkylinesLink.Application.Simulation;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeMilestones
    {
        private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        private static readonly FieldInfo? PendingField = typeof(MilestoneUISystem).GetField("m_UnlockedMilestoneBinding", PrivateInstance);
        private static readonly FieldInfo? CallbackField = typeof(TriggerBinding).GetField("m_Callback", PrivateInstance);

        internal static ValueBinding<Entity>? PendingBinding(World world) => PendingBinding(world.GetExistingSystemManaged<MilestoneUISystem>());

        private static ValueBinding<Entity>? PendingBinding(MilestoneUISystem? milestones) =>
            milestones != null && PendingField?.GetValue(milestones) is ValueBinding<Entity> binding &&
            binding.attached && binding.group == "milestone" && binding.name == "unlockedMilestone" ? binding : null;

        internal static MilestoneCapture? Capture(UpdateSystem update, WorldContextSnapshot scope) => Capture(update, scope, out _, out _);

        internal static MilestoneCloseFinished Apply(UpdateSystem update, string operationId, WorldContextSnapshot scope,
            MilestoneCloseTarget target, Action<Action> applyIfCurrent)
        {
            var capture = Capture(update, scope, out var binding, out var close);
            if (capture == null) return Reject("MILESTONE_CLOSE_UNAVAILABLE");
            var pending = capture.Pending;
            if (pending == null || !pending.Matches(target)) return Reject("MILESTONE_POPUP_CHANGED");
            if (pending.BlockedBy != null) return Reject("MILESTONE_" + pending.BlockedBy);
            if (!Colossal.TaskManager.instance.Complete(SaveHelpers.kSaveLoadTaskName).IsCompleted)
                return Reject("MILESTONE_SAVE_LOAD_BARRIER");

            bool invoked = false;
            try
            {
                applyIfCurrent(() => { invoked = true; close!(); });
                if (!invoked) return Reject("MILESTONE_COMMIT_GUARD_REJECTED");
                bool closed = binding!.attached && binding.value == Entity.Null;
                return new MilestoneCloseFinished(operationId, SubmissionKnowledge.Submitted,
                    closed ? "MILESTONE_CLOSE_VERIFIED" : "MILESTONE_CLOSE_UNCONFIRMED", closed);
            }
            catch (Exception)
            {
                return invoked ? new MilestoneCloseFinished(operationId, SubmissionKnowledge.Unknown, "MILESTONE_CLOSE_UNCONFIRMED")
                    : Reject("MILESTONE_COMMIT_GUARD_REJECTED");
            }

            MilestoneCloseFinished Reject(string reason) => new MilestoneCloseFinished(operationId, SubmissionKnowledge.NotSubmitted, reason);
        }

        private static MilestoneCapture? Capture(UpdateSystem update, WorldContextSnapshot scope,
            out ValueBinding<Entity>? pending, out Action? close)
        {
            pending = null;
            close = null;
            var ui = NativeMenuBindings.ReadyManager(scope)?.userInterface;
            if (ui == null || update.World is not { IsCreated: true } world ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update)) return null;
            var milestones = world.GetExistingSystemManaged<MilestoneUISystem>();
            pending = PendingBinding(milestones);
            var city = world.GetExistingSystemManaged<CitySystem>();
            var configuration = world.GetExistingSystemManaged<CityConfigurationSystem>();
            var entities = world.EntityManager;
            if (pending == null || city == null || configuration == null || !entities.Exists(city.City) ||
                !entities.HasComponent<MilestoneLevel>(city.City)) return null;

            int achieved = entities.GetComponentData<MilestoneLevel>(city.City).m_AchievedMilestone;
            Entity entity = pending.value;
            if (entity == Entity.Null) return new MilestoneCapture(scope, achieved, city.XP, configuration.unlockAll, null);
            if (!entities.Exists(entity) || !entities.HasComponent<MilestoneData>(entity)) return null;

            var data = entities.GetComponentData<MilestoneData>(entity);
            var screen = world.GetExistingSystemManaged<GameScreenUISystem>();
            var overlay = ui.overlayBindings;
            string? blockedBy;
            if (data.m_IsVictory && Platform.Consoles.IsPlatformSet(UnityEngine.Application.platform)) blockedBy = "VICTORY_FLOW";
            else if (configuration.unlockAll || data.m_Index > achieved ||
                entities.HasComponent<Locked>(entity) && entities.IsComponentEnabled<Locked>(entity)) blockedBy = "INELIGIBLE";
            else if (screen == null || overlay == null) blockedBy = "SOURCE_UNAVAILABLE";
            else if (screen.activeScreen != GameScreenUISystem.GameScreen.Main || overlay.currentlyActiveScreen != OverlayScreen.None)
                blockedBy = "UI_OBSCURED";
            else blockedBy = (close = CloseAction(ui, milestones!)) == null ? "SOURCE_UNAVAILABLE" : null;

            return new MilestoneCapture(scope, achieved, city.XP, configuration.unlockAll,
                new PendingMilestone(data.m_Index, entity.Index, entity.Version, blockedBy));
        }

        private static Action? CloseAction(UserInterface ui, MilestoneUISystem milestones)
        {
            TriggerBinding? trigger = null;
            foreach (var candidate in ui.bindings.bindings)
            {
                if (candidate is not BindingBase binding || binding.group != "milestone" || binding.name != "clearUnlockedMilestone") continue;
                if (trigger != null || binding is not TriggerBinding actual) return null;
                trigger = actual;
            }
            return trigger?.attached == true && CallbackField?.GetValue(trigger) is Action action &&
                ReferenceEquals(action.Target, milestones) && action.Method.DeclaringType == typeof(MilestoneUISystem) &&
                action.Method.Name == "ClearUnlockedMilestone" ? action : null;
        }
    }
}
