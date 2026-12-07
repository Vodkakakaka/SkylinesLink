using System;
using Colossal.Entities;
using Game;
using Game.Prefabs;
using Game.Routes;
using Game.SceneFlow;
using Game.UI;
using Game.UI.InGame;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using Unity.Collections;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static partial class NativeTransportVehicleOptions
    {
        internal static TransportVehicleSelectionFinished ReplaceSelection(UpdateSystem update, string id,
            WorldContextSnapshot scope, TransportVehicleSelectionTarget target, Action<Action> applyIfCurrent)
        {
            const string prefix = "TRANSPORT_VEHICLE_SELECTION_";
            if (NativeMenuBindings.ReadyManager(scope) is not { } manager ||
                update.World is not { IsCreated: true } world || !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update))
                return Reject("CONTEXT_UNAVAILABLE");
            if (world.GetExistingSystemManaged<GameScreenUISystem>()?.activeScreen != GameScreenUISystem.GameScreen.Main ||
                manager.userInterface?.overlayBindings?.currentlyActiveScreen != OverlayScreen.None)
                return Reject("UI_BARRIER");
            if (!Colossal.TaskManager.instance.Complete(SaveHelpers.kSaveLoadTaskName).IsCompleted)
                return Reject("SAVE_LOAD_BUSY");

            var entities = world.EntityManager;
            var line = new Entity { Index = target.Index, Version = target.Version };
            bool secondary = target.Column == "secondary";
            if (ReadSelected(entities, line, secondary, true, out var lineData, out var selected) is { } readError)
                return Reject(readError);
            var current = SelectionVersion(selected, secondary);
            if (current != target.ExpectedVersion) return Reject("VERSION_CHANGED");
            if (target.Models.Count != 0)
            {
                if (world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs) return Reject("SOURCE_UNAVAILABLE");
                using var primary = new NativeList<Entity>(Allocator.Temp);
                using var secondaryModels = new NativeList<Entity>(Allocator.Temp);
                if (ReadCandidates(update, world, lineData, primary, secondaryModels, out _, out _) is { } candidatesError)
                    return Reject(candidatesError);
                var options = secondary ? secondaryModels : primary;
                foreach (var model in target.Models)
                {
                    var prefab = new Entity { Index = model.Index, Version = model.Version };
                    if (!options.Contains(prefab) || !NativePlacementAssets.IsRegisteredEntity(entities, prefab) ||
                        !NativePlacementAssets.TryGetRegistration(prefabs, prefab, out var registered) ||
                        registered is not VehiclePrefab || entities.HasEnabledComponent<Locked>(prefab))
                        return Reject("MODEL_NOT_ELIGIBLE");
                }
            }
            if (current == target.DesiredVersion)
                return new TransportVehicleSelectionFinished(id, SubmissionKnowledge.NotSubmitted, prefix + "UNCHANGED", current);

            var other = SelectionVersion(selected, !secondary);
            using var replacement = new NativeList<VehicleModel>(Math.Max(selected.Length, target.Models.Count), Allocator.Temp);
            int nextModel = 0;
            foreach (var previous in selected)
                Append(previous);
            while (nextModel < target.Models.Count)
                Append(default);

            bool entered = false;
            try
            {
                // The native panel writes this buffer on the same game thread.
                // Prepare the replacement first and commit a single copy.
                applyIfCurrent(() => {
                    entered = true;
                    selected.CopyFrom(replacement.AsArray());
                });
            }
            catch (Exception)
            {
                return entered ? new TransportVehicleSelectionFinished(id, SubmissionKnowledge.Unknown, prefix + "UNCONFIRMED")
                    : Reject("COMMIT_GUARD_REJECTED");
            }
            if (!entered) return Reject("COMMIT_GUARD_REJECTED");
            var observed = SelectionVersion(selected, secondary);
            if (observed != target.DesiredVersion || SelectionVersion(selected, !secondary) != other)
                return new TransportVehicleSelectionFinished(id, SubmissionKnowledge.Submitted, prefix + "UNCONFIRMED");
            world.GetExistingSystemManaged<SelectedInfoUISystem>()?.RequestUpdate();
            return new TransportVehicleSelectionFinished(id, SubmissionKnowledge.Submitted, prefix + "VERIFIED", observed);

            void Append(VehicleModel row)
            {
                var entity = Entity.Null;
                if (nextModel < target.Models.Count)
                {
                    var next = target.Models[nextModel++];
                    entity = new Entity { Index = next.Index, Version = next.Version };
                }
                if (secondary) row.m_SecondaryPrefab = entity; else row.m_PrimaryPrefab = entity;
                if (row.m_PrimaryPrefab != Entity.Null || row.m_SecondaryPrefab != Entity.Null) replacement.Add(row);
            }

            TransportVehicleSelectionFinished Reject(string reason) =>
                new(id, SubmissionKnowledge.NotSubmitted, prefix + reason);
        }
    }
}