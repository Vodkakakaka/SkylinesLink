using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;
using Member = SkylinesLink.Contracts.BulldozerResultMembersEntriesItem;
using Record = SkylinesLink.Contracts.BulldozerResultSuppressedEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeBulldozer
    {
        private const string Components = "Better_Bulldozer.Components.";
        private Type RemovedType => TypeOf(provider, Components + "PermanentlyRemovedSubElementPrefab");
        private Type RecordType => TypeOf(provider, Components + "OwnerRecord");
        private bool Live(Entity id) => NativeEntityRead.Published(Entities, id);
        private Entity Asset(Entity id) => Entities.TryGetComponent<PrefabRef>(id, out var value) ? value.m_Prefab : Entity.Null;
        private string? AssetName(Entity id) => id != Entity.Null && NativePlacementAssets.TryGetRegistered(Entities,
            prefabs, id, out var prefab) ? NativeTextFact.Read(() => prefab!.name, 128).Value : null;

        private string Category(Entity id)
        {
            var em = Entities;
            if (em.HasComponent<Game.Buildings.ServiceUpgrade>(id)) return "serviceUpgrade";
            if (em.HasComponent<Game.Buildings.Building>(id)) return "Buildings";
            if (em.HasComponent<Edge>(id)) return "Networks";
            if (em.HasComponent<Node>(id)) return "node";
            if (em.HasComponent<Lane>(id)) return "lane";
            if (em.HasComponent<Game.Areas.Area>(id)) return "Surfaces";
            if (em.HasComponent<Game.Objects.Tree>(id)) return "Trees";
            if (em.HasComponent<Game.Objects.Plant>(id)) return "Plants";
            if (em.TryGetBuffer<SubMesh>(Asset(id), true, out var meshes) && meshes.Length != 0 &&
                em.TryGetComponent<MeshData>(meshes[0].m_SubMesh, out var mesh) && (mesh.m_State & MeshFlags.Decal) != 0)
                return "Decals";
            return em.HasComponent<Game.Objects.Static>(id) ? "Props" : "other";
        }

        private List<Record> Records(Entity owner)
        {
            if (!Live(owner)) throw new ModUnavailable("BULLDOZER_OWNER_CHANGED");
            var rows = new List<Record>();
            var type = RecordType;
            foreach (var entry in NativeComponentValues.Buffer(Entities, owner, RemovedType))
            {
                var id = Get<Entity>(entry, "m_RecordEntity");
                if (id == Entity.Null) throw new ModUnavailable("BULLDOZER_RECORD_MISSING");
                var asset = Live(id) ? Asset(id) : Entity.Null;
                var record = asset == Entity.Null ? null : NativeComponentValues.Read(Entities, id, type);
                var name = AssetName(asset);
                rows.Add(new Record { Record = Ref(id), Prefab = asset == Entity.Null ? null : Ref(asset), Name = name,
                    Valid = record != null && Get<Entity>(record, "m_Owner") == owner && name != null });
            }
            return rows;
        }

        private BulldozerResultSuppressed Suppressed(ModScope scope, ModEntity owner, ModPage? page)
        {
            var rows = Records(Resolve(owner));
            int revision = Revision(rows.Select(r => Id(Resolve(r.Record)) + r.Name + r.Valid).Prepend(Id(Resolve(owner))));
            var window = new Window(page, revision, rows.Count);
            return new BulldozerResultSuppressed { Kind = "suppressed", Owner = owner, Scope = scope,
                Total = rows.Count, Revision = revision, Offset = window.Offset, Next = window.Next,
                Entries = rows.GetRange(window.Offset, window.End - window.Offset) };
        }

        private bool OnOwnedLand(Entity id)
        {
            bool Within(Unity.Mathematics.float3 position) =>
                NativeBuildingPlacement.ReadTile(world, position.xz).State == "owned";
            if (Entities.TryGetComponent<Game.Objects.Transform>(id, out var pose)) return Within(pose.m_Position);
            if (Entities.TryGetComponent<Node>(id, out var node)) return Within(node.m_Position);
            return Entities.TryGetComponent<Curve>(id, out var c) && Within(c.m_Bezier.a) &&
                Within(c.m_Bezier.b) && Within(c.m_Bezier.c) && Within(c.m_Bezier.d);
        }

        private string? DecorationBarrier(Entity owner, Entity id)
        {
            var em = Entities;
            if (!Live(id) || !em.TryGetComponent<Owner>(id, out var link) || link.m_Owner != owner)
                return "BULLDOZER_OWNER_CHANGED";
            if (!em.HasComponent<Game.Objects.Static>(id) || em.HasComponent<Game.Buildings.ServiceUpgrade>(id) ||
                em.HasComponent<Game.Buildings.Building>(id) || em.HasComponent<Game.Buildings.Extension>(id) ||
                em.HasComponent<Game.Areas.Extractor>(id) || em.HasComponent<Game.Objects.ActivityLocation>(id) ||
                em.HasComponent<Game.Objects.OutsideConnection>(id) || em.HasComponent<Game.Tools.EditorContainer>(id) ||
                em.HasComponent<Game.Objects.Moving>(id) || em.HasComponent<Game.Objects.Quantity>(id) ||
                em.TryGetBuffer<Game.Objects.SubObject>(id, true, out var objects) && objects.Length > 0 ||
                em.TryGetBuffer<Game.Net.SubLane>(id, true, out var lanes) && lanes.Length > 0 ||
                em.TryGetBuffer<Game.Net.SubNet>(id, true, out var nets) && nets.Length > 0 ||
                em.TryGetBuffer<Game.Areas.SubArea>(id, true, out var areas) && areas.Length > 0)
                return "BULLDOZER_FUNCTIONAL_ELEMENT";
            if (!NativePlacementAssets.TryGetRegistered(em, prefabs, Asset(id), out var asset) ||
                asset is not StaticObjectPrefab || asset is MarkerObjectPrefab)
                return "BULLDOZER_UNSUPPORTED_ELEMENT";
            return OnOwnedLand(id) ? null : "LAND_NOT_CONFIRMED";
        }

        private BulldozerResultMembers Members(ModScope scope, ModEntity reference, ModPage? page)
        {
            var owner = Resolve(reference);
            var suppressed = new HashSet<Entity>(Records(owner).Where(e => e.Valid).Select(e => Resolve(e.Prefab!)));
            var em = Entities;
            var keys = new List<(Entity Id, string Role)>();
            void Add(Entity entity, string role)
            {
                if (Live(entity)) keys.Add((entity, role));
            }
            if (em.TryGetBuffer<Game.Objects.SubObject>(owner, true, out var objects))
                foreach (var part in objects) Add(part.m_SubObject, "object");
            if (em.TryGetBuffer<Game.Net.SubNet>(owner, true, out var nets))
                foreach (var net in nets) Add(net.m_SubNet, "network");
            if (em.TryGetBuffer<Game.Net.SubLane>(owner, true, out var lanes))
                foreach (var lane in lanes) Add(lane.m_SubLane, "lane");
            if (em.TryGetBuffer<Game.Areas.SubArea>(owner, true, out var areas))
                foreach (var area in areas) Add(area.m_Area, "area");
            bool owned = OnOwnedLand(owner);
            var revision = Revision(keys.Select(k => k.Role + Id(k.Id) + "/" + Id(Asset(k.Id)))
                .Prepend(Id(owner) + "/" + owned).Concat(suppressed.OrderBy(p => p.Index).Select(Id)));
            var window = new Window(page, revision, keys.Count);
            var rows = new List<Member>();
            for (int i = window.Offset; i < window.End; i++)
            {
                var (id, role) = keys[i];
                var asset = Asset(id);
                string? reason = !owned ? "LAND_NOT_CONFIRMED" : role == "object"
                    ? DecorationBarrier(owner, id) : "BULLDOZER_FUNCTIONAL_ELEMENT";
                rows.Add(new Member { Ref = Ref(id), Prefab = asset == Entity.Null ? null : Ref(asset),
                    Category = Category(id), Role = role, Name = AssetName(asset), Removable = reason == null,
                    Reason = reason, Suppressed = suppressed.Contains(asset) });
            }
            return new BulldozerResultMembers { Kind = "members", Owner = reference, Scope = scope, Total = keys.Count,
                Revision = revision, Offset = window.Offset, Next = window.Next, Entries = rows };
        }
    }
}
