using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;
using ParameterRow = SkylinesLink.Contracts.NetworksResultParametersEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeNetworks
    {
        // Connect also keeps internal endpoint vectors. Only expose parameters
        // with a live handle in the current selection and curve mode.
        private IDictionary? ConnectHandles() => Mode == "Connect" && Name(Tool, "Phase") == "Ready"
            ? baseTool.GetField("m_ParameterHandles", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(Tool) as IDictionary : null;

        private void DescribeHandle(object parameter, ParameterRow row)
        {
            if (ConnectHandles()?[parameter] is not List<Entity> { Count: 1 } handles ||
                !world.EntityManager.Exists(handles[0]))
                throw new ModUnavailable("NETWORK_HANDLE_UNAVAILABLE");

            var entity = handles[0];
            object? Component(string name) => NativeComponentValues.Read(world.EntityManager, entity,
                TypeOf(provider, "NetworkTools.Components.Handles.NT_Handle" + name));
            var value = Get<float3>(parameter, "Value");
            row.Handle = new() { Ref = Ref(entity), Value = new() { X = value.x, Y = value.y, Z = value.z } };
            if (Component("Rotation") is { } rotation)
            {
                if (!Get<float3>(rotation, "Normal").Equals(math.up()))
                    throw new ModUnavailable("NETWORK_HANDLE_UNSUPPORTED");
                row.Type = "direction";
                var axis = Get<float3>(rotation, "ReferenceDirection");
                row.Handle.Axis = new() { X = axis.x, Y = axis.y, Z = axis.z };
            }
            else if (Component("Constraints") is { } constraints)
            {
                if (Name(constraints, "Flags") != "SnapToAxis") throw new ModUnavailable("NETWORK_HANDLE_UNSUPPORTED");
                row.Type = "axis";
                var origin = Get<float3>(constraints, "Origin");
                var axis = Get<float3>(constraints, "SnapAxis");
                row.Handle.Origin = new() { X = origin.x, Y = origin.y, Z = origin.z };
                row.Handle.Axis = new() { X = axis.x, Y = axis.y, Z = axis.z };
            }
            else row.Type = "position";
        }

        private void SetHandle(ModCall call, NetworksApplyQueryTargetHandle change)
        {
            var parameter = Parameter(change.Key);
            var row = Row(parameter, ActiveMask);
            if (!row.Editable || row.Handle is not { } handle || Resolve(handle.Ref) != Resolve(change.Ref))
                throw new ModUnavailable("NETWORK_HANDLE_CHANGED");
            var expected = new float3((float)change.Expected.X, (float)change.Expected.Y, (float)change.Expected.Z);
            var target = new float2((float)change.Desired.X, (float)change.Desired.Z);
            var current = Get<float3>(parameter, "Value");
            var value = new float3(target.x, current.y, target.y);
            if (handle.Axis is { } a)
            {
                var axis = new float3((float)a.X, (float)a.Y, (float)a.Z);
                float length = math.lengthsq(axis.xz);
                if (length < 1e-6f) throw new ModUnavailable("NETWORK_HANDLE_AXIS_UNAVAILABLE");
                if (handle.Origin is { } o)
                {
                    var origin = new float3((float)o.X, (float)o.Y, (float)o.Z);
                    value = origin + axis * (math.dot(target - origin.xz, axis.xz) / length);
                }
                else
                {
                    if (math.lengthsq(target) < 1e-6f) throw new ModUnavailable("NETWORK_DIRECTION_REQUIRED");
                    var normal = math.cross(math.up(), axis);
                    float angle = math.atan2(math.dot(target, normal.xz), math.dot(target, axis.xz));
                    value = axis * math.cos(angle) + normal * math.sin(angle);
                }
            }
            if (!Change(call, current, expected, value)) return;
            if (!math.all(math.isfinite(value)) ||
                row.Type != "direction" && NativeBuildingPlacement.ReadTile(world, value.xz).State != "owned")
                throw new ModUnavailable("NETWORK_HANDLE_OUTSIDE_AREA");

            // The public parameter setter synchronizes the handle entity, mirrors
            // dependent control points and rebuilds the provider's own preview.
            var property = parameter.GetType().GetProperty("Value");
            if (property?.GetSetMethod() == null) throw new ModUnavailable("NETWORK_HANDLE_UNAVAILABLE");
            call.Submit(() => property.SetValue(parameter, value));
            call.Follow(8, () =>
            {
                if (!ReferenceEquals(tools.activeTool, Tool) ||
                    ConnectHandles()?[parameter] is not List<Entity> { Count: 1 } handles ||
                    handles[0] != Resolve(change.Ref)) throw new ModUnavailable("NETWORK_HANDLE_CHANGED");
                if (Get<float3>(parameter, "Value").Equals(value))
                    call.Finish("NETWORK_HANDLE_CONFIRMED", "changed", row.Key, 1);
            });
        }
    }
}
