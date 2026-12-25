using System;
using System.Globalization;
using System.Linq;
using Game.Tools;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativePlacemaker
    {
        internal void Apply(ModCall call, PlacemakerApplyQueryTarget target)
        {
            var api = new Binding(call.World);
            if (target is PlacemakerApplyQueryTargetOpen) { Open(call, api); return; }
            if (target is PlacemakerApplyQueryTargetRenameGroup rename) { Rename(call, api, rename); return; }
            var owner = Owner(call.Scope, api) ?? throw new ModUnavailable("DRAFT_NOT_OWNED");
            if (Get<bool>(api.Tool, "Building")) throw new ModUnavailable("BUILD_IN_PROGRESS");
            if (target is PlacemakerApplyQueryTargetBuild build) { Build(call, owner, build); return; }
            string ticket = target switch
            {
                PlacemakerApplyQueryTargetOutline q => q.Ticket,
                PlacemakerApplyQueryTargetBlock q => q.Ticket,
                PlacemakerApplyQueryTargetNumber q => q.Ticket,
                PlacemakerApplyQueryTargetToggle q => q.Ticket,
                PlacemakerApplyQueryTargetChoice q => q.Ticket,
                PlacemakerApplyQueryTargetMarker q => q.Ticket,
                PlacemakerApplyQueryTargetCancel q => q.Ticket,
                _ => throw new ModUnavailable("MOD_ACTION_UNAVAILABLE"),
            };
            if (ticket != owner.Id) throw new ModUnavailable("DRAFT_CHANGED");
            if (target is PlacemakerApplyQueryTargetCancel) { Cancel(call, owner); return; }
            if (api.IgnoringErrors() || !owner.Rules.Active) throw new ModUnavailable("COLLISION_RULES_CHANGED");
            switch (target)
            {
                case PlacemakerApplyQueryTargetOutline outline:
                    var corners = outline.Points.Select(p => new float3((float)p.X, 0, (float)p.Z)).ToArray();
                    Select(call, owner, outline.RecipeId, "SuiteDrawOutline", corners);
                    break;
                case PlacemakerApplyQueryTargetBlock block:
                    Select(call, owner, block.RecipeId, "SuiteSelectBlockAt", Point(block.At));
                    break;
                case PlacemakerApplyQueryTargetNumber number:
                    SetValue(call, owner, number.Path, number.ControlId, "Slider", number.Value);
                    break;
                case PlacemakerApplyQueryTargetToggle toggle:
                    SetValue(call, owner, toggle.Path, toggle.ControlId, "Toggle", toggle.Value);
                    break;
                case PlacemakerApplyQueryTargetChoice choice:
                    SetValue(call, owner, choice.Path, choice.ControlId, "Choice", choice.Value);
                    break;
                case PlacemakerApplyQueryTargetMarker marker:
                    AddMarker(call, owner, marker);
                    break;
            }
        }

        private void Open(ModCall call, Binding api)
        {
            if (Owner(call.Scope, api) is { } existing)
            {
                call.Finish("DRAFT_ALREADY_OPEN", "unchanged", existing.Id);
                return;
            }
            if (draft != null || api.Tools.activeTool is not DefaultToolSystem ||
                api.Tools.selected != Entity.Null || Get<bool>(api.Tool, "Building") ||
                Get<bool>(api.Tool, "SuiteHasSelection") || Get<bool>(api.Tool, "Modified") ||
                Get<bool>(api.Tool, "CanUndo") || Get<bool>(api.Tool, "CanRedo") ||
                Get<int>(api.Tool, "EditingGroup") != 0 || Get<bool>(api.Tool, "Dragging") ||
                Get<bool>(api.Tool, "Painter") || Get<bool>(api.Tool, "StudioMode") || Get<bool>(api.Tool, "OutgrowMode"))
                throw new ModUnavailable("PLAYER_TOOL_ACTIVE");
            if (api.IgnoringErrors()) throw new ModUnavailable("NORMAL_COLLISIONS_REQUIRED");
            var owner = new Draft(call.Scope, api);
            call.Submit(() =>
            {
                try
                {
                    owner.Rules.Enter();
                    Call(api.Tool, "Toggle");
                    if (!api.Active) throw new ModUnavailable("TOOL_ACTIVATION_FAILED");
                    draft = owner;
                }
                catch { owner.Rules.Dispose(); throw; }
            });
            call.Follow(8, () =>
            {
                if (!api.Active) { Release(); call.Fail("TOOL_CHANGED"); return; }
                if (!Get<bool>(api.Tool, "WasRunning")) return;
                owner.Capture();
                if (Get<int>(api.Recipes, "Version") <= 0 || Count(api.Recipes, "Entries") == 0)
                    call.Fail("RECIPES_UNAVAILABLE");
                else if (api.IgnoringErrors() || !owner.Rules.Active) call.Fail("COLLISION_RULES_CHANGED");
                else call.Finish("PLACEMAKER_OPEN", "prepared", owner.Id);
            });
        }

        private static float2 Point(ModPoint point) => new((float)point.X, (float)point.Z);

        private static void Select(ModCall call, Draft owner, string recipe, string method, object area)
        {
            var api = owner.Api;
            if (recipe == "polishGardens" || Call(api.Recipes, "Find", recipe) == null ||
                Call(api.Recipes, "IsShelved", recipe) is not false) throw new ModUnavailable("RECIPE_UNAVAILABLE");
            // These are Placemaker's public geometric selection methods. They project
            // onto the terrain and run its outline or block validation without mouse input.
            bool accepted = false;
            var settings = Get<object>(TypeOf(api.Assembly, "Placemaker.Game.Tool.ToolRegistration"), "Settings");
            int previousMode = Get<int>(settings, "LastAreaMode");
            string previousRecipe = Get<string>(settings, "LastRecipe");
            call.Submit(() =>
            {
                owner.Preview = null;
                try
                {
                    Call(api.Tool, "SelectRecipe", recipe);
                    if (Label(api.Tool, "RecipeId") == recipe)
                        accepted = Call(api.Tool, method, area, null) is true;
                }
                finally
                {
                    // Both selection APIs automatically persist the last UI choices and
                    // reapply construction defaults. Restore them before the next update.
                    try
                    {
                        if (Get<int>(settings, "LastAreaMode") != previousMode ||
                            Get<string>(settings, "LastRecipe") != previousRecipe)
                        {
                            settings.GetType().GetProperty("LastAreaMode")!.SetValue(settings, previousMode);
                            settings.GetType().GetProperty("LastRecipe")!.SetValue(settings, previousRecipe);
                            Call(settings, "ApplyAndSave");
                        }
                    }
                    finally { owner.Rules.Enter(); owner.Capture(); }
                }
            });
            if (!accepted || !Get<bool>(api.Tool, "AreaClosed") || ModApi.Read(api.Tool, "Shape") == null)
            {
                call.Fail("SELECTION_REFUSED");
                return;
            }
            call.Finish("AREA_SELECTED", "prepared", owner.Id);
        }

        private static void SetValue(ModCall call, Draft owner, string path, string id, string kind, object value)
        {
            var api = owner.Api;
            var step = Step(api, path);
            var schema = Control(api, step, id);
            if (Name(schema, "Kind") != kind || ControlBarrier(api, path, step, schema) != null)
                throw new ModUnavailable("CONTROL_UNAVAILABLE");
            if (value is double number)
            {
                double min = Get<double>(schema, "Min"), max = Get<double>(schema, "Max");
                if (min >= max || number < min || number > max) throw new ModUnavailable("VALUE_OUT_OF_RANGE");
            }
            if (value is string choice && !Items(Get<object>(schema, "Options")).Any(option =>
                Get<string>(option, "Value") == choice && !Get<bool>(option, "Retired")))
                throw new ModUnavailable("CHOICE_UNAVAILABLE");
            bool Same() => Equals(Value(Step(api, path), schema), value);
            if (Same()) { call.Finish("CONTROL_ALREADY_SET", "unchanged", owner.Id); return; }
            string token = Newtonsoft.Json.JsonConvert.SerializeObject(value);
            call.Submit(() =>
            {
                Call(api.Tool, "SetValue", path, id, token);
                owner.Capture();
            });
            if (!Same()) call.Fail("CONTROL_UNCONFIRMED");
            else call.Finish("CONTROL_SET", "prepared", owner.Id);
        }

        private static void AddMarker(ModCall call, Draft owner, PlacemakerApplyQueryTargetMarker request)
        {
            var api = owner.Api;
            var primary = api.Primary(api.Facts);
            if (Name(primary, "Kind") != "PlaceMarkers" || Label(primary, "StepPath", 160) != request.Step)
                throw new ModUnavailable("MARKER_NOT_REQUESTED");
            int before = Count(Step(api, request.Step), "Markers");
            call.Submit(() =>
            {
                Call(api.Tool, "SuiteAddMarker", Point(request.Near), null);
                owner.Capture();
            });
            if (Count(Step(api, request.Step), "Markers") != before + 1) call.Fail("MARKER_UNCONFIRMED");
            else call.Finish("MARKER_ADDED", "prepared", owner.Id, 1);
        }

        private void Cancel(ModCall call, Draft owner)
        {
            var api = owner.Api;
            call.Submit(() =>
            {
                // Opening requires empty history. Undo only our own draft edits,
                // including value changes that ClearArea alone would leave behind.
                for (int step = 0; step < 80 && Get<bool>(api.Tool, "CanUndo"); step++)
                    Call(api.Tool, "Undo");
                if (!Get<bool>(api.Tool, "CanUndo") && !Get<bool>(api.Tool, "Modified") &&
                    !Get<bool>(api.Tool, "SuiteHasSelection") && Get<bool>(api.Tool, "CanRedo"))
                    Call(api.Tool, "SuiteResetHistory");
                Call(api.Tool, "Close");
            });
            call.Follow(8, () =>
            {
                if (api.Active || Get<bool>(api.Tool, "WasRunning")) return;
                bool cleared = !Get<bool>(api.Tool, "SuiteHasSelection") && !Get<bool>(api.Tool, "Building") &&
                    !Get<bool>(api.Tool, "Modified") && !Get<bool>(api.Tool, "CanUndo") &&
                    !Get<bool>(api.Tool, "CanRedo") && Get<int>(api.Tool, "ClearPreviewHidden") == 0;
                Release();
                if (cleared) call.Finish("PREVIEW_CANCELLED", "cancelled", owner.Id);
                else call.Fail("TOOL_CLOSE_UNCONFIRMED");
            });
        }

        private static void Rename(ModCall call, Binding api, PlacemakerApplyQueryTargetRenameGroup request)
        {
            int id = (int)request.GroupId;
            var groups = api.Groups;
            var info = Group(groups, id);
            if (Get<int>(groups, "Version") != request.Revision || Call(groups, "IsRemoving", id) is not false ||
                Get<bool>(api.Tool, "Building") || Get<int>(api.Tool, "EditingGroup") == id ||
                (ModApi.Read(info, "CustomName") as string ?? "") != (request.ExpectedName ?? ""))
                throw new ModUnavailable("GROUP_CHANGED");
            if (request.Name.Trim() != request.Name || request.Name.Any(char.IsControl))
                throw new ModUnavailable("INVALID_NAME");
            string reference = id.ToString(CultureInfo.InvariantCulture);
            if (request.Name == request.ExpectedName)
            {
                call.Finish("GROUP_NAME_UNCHANGED", "unchanged", reference);
                return;
            }
            call.Submit(() => Call(api.Tool, "RenameGroup", id, request.Name));
            if (Label(Group(groups, id), "CustomName") == request.Name)
                call.Finish("GROUP_RENAMED", "changed", reference, 1);
            else call.Fail("GROUP_NAME_UNCONFIRMED");
        }
    }
}
