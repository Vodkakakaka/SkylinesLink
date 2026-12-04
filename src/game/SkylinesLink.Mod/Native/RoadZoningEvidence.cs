using System;
using System.IO;
using System.Security.Cryptography;
using Game.Net;
using Game.Prefabs;
using Game.Zones;
using SkylinesLink.Application.Context;
using Unity.Entities;
using Unity.Mathematics;

namespace SkylinesLink.Mod.Native
{
    internal static class RoadZoningEvidence
    {
        internal static void WriteRequest(BinaryWriter writer, WorldContextSnapshot scope, Entity road, Edge edge, Entity prefab, string sides)
        {
            writer.Write("SkylinesLink/road-zoning-candidate/3");
            writer.Write(scope.InstanceId);
            writer.Write(scope.Generation);
            WriteEntity(writer, road);
            WriteEntity(writer, edge.m_Start);
            WriteEntity(writer, edge.m_End);
            WriteEntity(writer, prefab);
            writer.Write(sides);
        }

        internal static void WriteBlock(BinaryWriter writer, Block block, ValidArea area, Game.Zones.BuildOrder order, int count)
        {
            WritePoint(writer, block.m_Position);
            writer.Write(block.m_Direction.x);
            writer.Write(block.m_Direction.y);
            writer.Write(block.m_Size.x);
            writer.Write(block.m_Size.y);
            writer.Write(area.m_Area.x);
            writer.Write(area.m_Area.y);
            writer.Write(area.m_Area.z);
            writer.Write(area.m_Area.w);
            writer.Write(order.m_Order);
            writer.Write(count);
        }

        internal static void WriteCell(BinaryWriter writer, Cell cell)
        {
            writer.Write((ushort)cell.m_State);
            writer.Write(cell.m_Zone.m_Index);
            writer.Write(cell.m_Height);
        }

        internal static void WriteEntrance(BinaryWriter writer, Entity entity, float roadPosition)
        {
            WriteEntity(writer, entity);
            writer.Write(roadPosition);
        }

        internal static void WriteDefinition(BinaryWriter writer, Curve curve, int fixedIndex, CompositionFlags current,
            CompositionFlags desired, SubReplacement[] replacements)
        {
            WritePoint(writer, curve.m_Bezier.a);
            WritePoint(writer, curve.m_Bezier.b);
            WritePoint(writer, curve.m_Bezier.c);
            WritePoint(writer, curve.m_Bezier.d);
            writer.Write(curve.m_Length);
            writer.Write(fixedIndex);
            WriteFlags(writer, current);
            WriteFlags(writer, desired);
            writer.Write(replacements.Length);
            foreach (var replacement in replacements)
            {
                WriteEntity(writer, replacement.m_Prefab);
                writer.Write((byte)replacement.m_Type);
                writer.Write((sbyte)replacement.m_Side);
                writer.Write((byte)replacement.m_AgeMask);
            }
        }

        internal static void WriteConnections(BinaryWriter writer, DynamicBuffer<ConnectedEdge> links)
        {
            var members = new Entity[links.Length];
            for (int i = 0; i < members.Length; i++) members[i] = links[i].m_Edge;
            Array.Sort(members, CompareEntity);
            writer.Write(members.Length);
            foreach (var member in members) WriteEntity(writer, member);
        }

        internal static void WriteEntity(BinaryWriter writer, Entity entity)
        {
            writer.Write(entity.Index);
            writer.Write(entity.Version);
        }

        internal static int CompareEntity(Entity first, Entity second)
        {
            int comparison = first.Index.CompareTo(second.Index);
            return comparison == 0 ? first.Version.CompareTo(second.Version) : comparison;
        }

        internal static string Compute(MemoryStream bytes)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(bytes.GetBuffer(), 0, (int)bytes.Length)).Replace("-", "").ToLowerInvariant();
        }

        private static void WriteFlags(BinaryWriter writer, CompositionFlags flags)
        {
            writer.Write((uint)flags.m_General);
            writer.Write((uint)flags.m_Left);
            writer.Write((uint)flags.m_Right);
        }

        private static void WritePoint(BinaryWriter writer, float3 point)
        {
            writer.Write(point.x);
            writer.Write(point.y);
            writer.Write(point.z);
        }
    }
}
