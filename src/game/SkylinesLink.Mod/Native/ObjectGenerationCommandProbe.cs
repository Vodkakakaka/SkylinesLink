#if SKYLINESLINK_INTEGRATION_PROBE
using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace SkylinesLink.Mod.Native
{
    internal static class ObjectGenerationCommandProbe
    {
        internal static JObject Capture(ObjectGenerationProducer producer, ObjectDefinitionPayload payload,
            EntityArchetype expectedArchetype, out GeneratedObjectPayload? generatedPayload)
        {
            if (producer == null || payload == null || !ReferenceEquals(producer.World, payload.Source) ||
                !producer.CompletedFor(payload) || producer.OutputCommandUpperBound != NativeBuildingRootCommands.CommandUpperBound ||
                !producer.ArchetypeMatches(expectedArchetype))
                throw new InvalidOperationException("OBJECT_GENERATION_COMMANDS_UNQUALIFIED");
            var records = new JArray();
            var writes = new List<GeneratedObjectWrite>(8);
            var root = NativeBuildingRootCommands.Read(producer.BorrowCompletedForInspection(payload), new NativeDefinitionCommands.Abi(),
                payload.RootCreation, payload.RootObject, expectedArchetype, Record);
            generatedPayload = root.CommandCount == 9 && writes.Count == 8
                ? new GeneratedObjectPayload(payload.Source, expectedArchetype, writes) : null;
            return Snapshot(root, records);

            void Record(NativeBuildingRootCommands.Command command)
            {
                var record = new JObject { ["kind"] = command.Kind, ["recordBytes"] = command.RecordBytes };
                if (command.Component is { } component)
                {
                    record["component"] = component.FullName;
                    if (command.Kind == "SetComponentEnabled") record["enabled"] = false;
                    else
                    {
                        record["componentBytes"] = command.ComponentSize;
                        record["entityOffsetCount"] = command.EntityOffsetCount;
                    }
                    if (GeneratedObjectWrite.TryCapture(component, command.Kind, command.Value, command.ComponentSize, out var write))
                        writes.Add(write);
                }
                records.Add(record);
            }
        }

        internal static JObject Snapshot(NativeBuildingRootCommands.Result root, JArray? records = null)
        {
            var transform = root.Transform;
            var temp = root.Temp;
            return new JObject {
                ["kind"] = "native-object-generation-command-observation",
                ["commandUpperBound"] = NativeBuildingRootCommands.CommandUpperBound, ["commandsObserved"] = root.CommandCount,
                ["createCommands"] = 1, ["componentWriteCommands"] = root.ComponentWrites, ["enabledWriteCommands"] = root.EnabledWrites,
                ["target"] = new JObject { ["index"] = root.Identity, ["version"] = root.Version },
                ["sourceArchetypeMatched"] = true,
                ["prefab"] = new JObject { ["index"] = root.Prefab.Index, ["version"] = root.Prefab.Version },
                ["transform"] = new JObject { ["position"] = Vector(transform.m_Position),
                    ["rotation"] = new JArray(transform.m_Rotation.value.x, transform.m_Rotation.value.y,
                        transform.m_Rotation.value.z, transform.m_Rotation.value.w) },
                ["temp"] = new JObject { ["originalIsNull"] = true, ["flags"] = (uint)temp.m_Flags,
                    ["curvePosition"] = temp.m_CurvePosition, ["value"] = temp.m_Value, ["cost"] = temp.m_Cost },
                ["commandEntityReferencesClosed"] = true, ["externalTargetCommands"] = 0,
                ["bufferCommands"] = 0, ["recordBytes"] = root.RecordBytes, ["recordBytesAreHeapBytes"] = false,
                ["commands"] = records, ["playbackCalled"] = false,
                ["tempEntityObserved"] = false, ["completeAttachmentsObserved"] = false,
                ["qualificationObserved"] = false, ["feesChargedObserved"] = false,
                ["scope"] = "One unplayed new-root command stream; final entities, attachments, eligibility and payment are not observed."
            };
        }

        private static JArray Vector(float3 value) => new JArray(value.x, value.y, value.z);
    }
}
#endif
