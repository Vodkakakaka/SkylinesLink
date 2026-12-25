using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Game.Prefabs;
using SkylinesLink.Contracts;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;
using ParameterRow = SkylinesLink.Contracts.NetworksResultParametersEntriesItem;
using ChoiceRow = SkylinesLink.Contracts.NetworksResultChoicesEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeNetworks
    {
        // Look up a provider-owned parameter first. Never treat an arbitrary key
        // supplied by a caller as the name of a UI binding or CLR property.
        private object[] Parameters
        {
            get
            {
                var handles = ConnectHandles();
                return Items(Get<object>(Tool, "Parameters")).Where(p =>
                    Get<bool>(p, "Bindable") || p.GetType().Name == "NetPrefabParameter" ||
                    p.GetType().Name == "Float3Parameter" && handles?.Contains(p) == true).ToArray();
            }
        }

        private object Parameter(string key)
        {
            var matches = Parameters.Where(p => Label(p, "Key") == key).Take(2).ToArray();
            if (matches.Length != 1 || matches[0].GetType().Assembly != provider)
                throw new ModUnavailable("NETWORK_PARAMETER_UNAVAILABLE");
            return matches[0];
        }

        private int ActiveMask => (int)Handler("GetActiveModeFlag").Invoke(Tool, null)!;

        // Both modes share RoadShapeTool. OnStartRunning restores its last
        // saved template *after* the provider chooses the new mode's default.
        private bool TemplateMatches(string value) => value == "Preserve" ||
            value.StartsWith(Mode == "ShapeCurve" ? "Curve" : "Slope", StringComparison.Ordinal);
        private bool WrongTemplate => RoadShape && !TemplateMatches(Name(Get<object>(Tool, "Template"), "Value")!);

        private ParameterRow Row(object parameter, int mask)
        {
            var modes = Get<int>(parameter, "Modes");
            var kind = parameter.GetType().Name;
            var row = new ParameterRow {
                Key = Get<string>(parameter, "Key"), Name = Label(parameter, "Label"), Type = kind,
                Visible = modes == 0 || (modes & mask) != 0, Persistent = Get<bool>(parameter, "Persist"),
            };
            switch (kind)
            {
                case "Float3Parameter":
                    DescribeHandle(parameter, row);
                    break;
                case "IntParameter":
                case "FloatParameter":
                    row.Type = kind == "IntParameter" ? "integer" : "number";
                    row.Number = Convert.ToDouble(ModApi.Read(parameter, "Value"), CultureInfo.InvariantCulture);
                    row.Minimum = Convert.ToDouble(ModApi.Read(parameter, "Min"), CultureInfo.InvariantCulture);
                    row.Maximum = Convert.ToDouble(ModApi.Read(parameter, "Max"), CultureInfo.InvariantCulture);
                    row.Scale = Get<float>(parameter, "DisplayScale");
                    break;
                case "BoolParameter":
                    row.Type = "option";
                    row.Value = Get<bool>(parameter, "Value") ? "true" : "false";
                    if (row.Key.EndsWith(".tunnel", StringComparison.Ordinal) && !Get<bool>(Tool, "TunnelAvailable"))
                        row.Visible = false;
                    break;
                case "EnumParameter`1":
                    row.Type = "choice";
                    row.Value = Name(parameter, "Value");
                    row.Number = Get<int>(parameter, "IntValue");
                    break;
                case "NetPrefabParameter":
                    row.Type = "asset";
                    var entity = Get<Entity>(parameter, "NetLanePrefabEntity");
                    if (entity == Entity.Null) entity = Get<Entity>(parameter, "NetPrefabEntity");
                    row.Asset = entity == Entity.Null ? null : Ref(entity);
                    var asset = ModApi.Read(parameter, "Prefab") as PrefabBase;
                    row.Value = asset != null && asset.name.Length is > 0 and <= 128 ? asset.name : null;
                    break;
            }
            row.Editable = row.Visible && !Anarchy && (row.Key == "roadShape.template" || !WrongTemplate) &&
                Mode is "Parallel" or "Generate" or "Connect" or "ShapeCurve" or "ShapeSlope"
                && row.Type is "integer" or "number" or "option" or "choice" or "asset" or "position" or "axis" or "direction";
            return row;
        }

        private NetworksResultParameters Describe(ModScope scope, ModPage? page)
        {
            var parameters = Parameters;
            var mask = ActiveMask;
            var revision = Revision(parameters.Select(p => Get<string>(p, "Key") + "=" + Call(p, "SerializeValue"))
                .Prepend(Mode + "/" + mask));
            var window = new Window(page, revision, parameters.Length);
            var data = new NetworksResultParameters
            {
                Kind = "parameters", Scope = scope, Total = parameters.Length, Offset = window.Offset,
                Revision = revision, Next = window.Next, Entries = new(),
            };
            for (int i = window.Offset; i < window.End; i++) data.Entries.Add(Row(parameters[i], mask));
            return data;
        }

        private List<ChoiceRow> Options(object parameter)
        {
            if (parameter.GetType().Name != "EnumParameter`1") throw new ModUnavailable("NOT_A_NETWORK_CHOICE");
            var type = Get<object>(parameter, "Value").GetType();
            var result = new List<ChoiceRow>();
            foreach (var option in Enum.GetNames(type))
            {
                if (Label(parameter, "Key") == "roadShape.template" && !TemplateMatches(option)) continue;
                result.Add(new ChoiceRow { Name = option, Value = Convert.ToInt32(Enum.Parse(type, option)) });
            }
            return result;
        }

        private NetworksResultChoices Choices(ModScope scope, string key, ModPage? page)
        {
            var rows = Options(Parameter(key));
            var revision = Revision(rows.Select(x => x.Name).Prepend(Mode + "/" + key));
            var window = new Window(page, revision, rows.Count);
            return new NetworksResultChoices
            {
                Kind = "choices", Scope = scope, Key = key, Total = rows.Count, Offset = window.Offset, Revision = revision,
                Next = window.Next, Entries = rows.GetRange(window.Offset, window.End - window.Offset),
            };
        }

        private void Edit(ModCall call, NetworksApplyQueryTarget target)
        {
            var key = target switch {
                NetworksApplyQueryTargetNumber n => n.Key, NetworksApplyQueryTargetOption b => b.Key,
                NetworksApplyQueryTargetChoice e => e.Key, _ => throw new ModUnavailable("MOD_ACTION_UNAVAILABLE"),
            };
            var parameter = Parameter(key);
            var row = Row(parameter, ActiveMask);
            if (!row.Editable) throw new ModUnavailable("NETWORK_PARAMETER_INACTIVE");
            void Send<T>(T value, Func<bool> confirm)
            {
                var update = Callback<Action<T>>(provider, "NetworkTools", "TRIGGER:" + row.Key);
                call.Submit(() => update(value));
                call.Follow(6, () =>
                {
                    if (!ReferenceEquals(tools.activeTool, Tool)) throw new ModUnavailable("MOD_TOOL_CHANGED");
                    if (confirm()) call.Finish("NETWORK_PARAMETER_CONFIRMED", "changed", row.Key, 1);
                });
            }
            switch (target)
            {
                case NetworksApplyQueryTargetNumber q when row.Type is "number" or "integer":
                    if (!(q.Desired >= row.Minimum && q.Desired <= row.Maximum))
                        throw new ModUnavailable("NETWORK_PARAMETER_OUT_OF_RANGE");
                    if (row.Type == "integer")
                    {
                        if (q.Desired != Math.Truncate(q.Desired)) throw new ModUnavailable("INTEGER_REQUIRED");
                        if (Change(call, row.Number!.Value, q.Expected, q.Desired))
                            Send((int)q.Desired, () => Get<int>(parameter, "Value") == q.Desired);
                    }
                    else if (Change(call, (float)row.Number!.Value, (float)q.Expected, (float)q.Desired))
                        Send((float)q.Desired, () => Get<float>(parameter, "Value") == (float)q.Desired);
                    break;
                case NetworksApplyQueryTargetOption q when row.Type == "option":
                    if (Change(call, Get<bool>(parameter, "Value"), q.Expected, q.Desired))
                        Send(q.Desired, () => Get<bool>(parameter, "Value") == q.Desired);
                    break;
                case NetworksApplyQueryTargetChoice q when row.Type == "choice":
                    var desired = Options(parameter).SingleOrDefault(x => x.Name == q.Desired)
                        ?? throw new ModUnavailable("NETWORK_OPTION_UNAVAILABLE");
                    if (Change(call, row.Value, q.Expected, q.Desired))
                        Send((int)desired.Value, () => Name(parameter, "Value") == q.Desired);
                    break;
                default: throw new ModUnavailable("NETWORK_PARAMETER_TYPE_MISMATCH");
            }
        }
    }
}
