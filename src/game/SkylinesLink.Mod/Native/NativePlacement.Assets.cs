using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Common;
using Game.Prefabs;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;
using Part = SkylinesLink.Contracts.PlacementResultPartsEntriesItem;
using Transform = Game.Objects.Transform;

namespace SkylinesLink.Mod.Native
{
    // Template geometry is local to the prefab. World-space geometry comes
    // from the tool preview and from the resulting entities, never from its name.
    internal sealed partial class NativePlacement
    {
        private readonly World world;
        private readonly PrefabSystem prefabs;
        private EntityManager Entities => world.EntityManager;
        private NativePlacement(World world)
        {
            this.world = world;
            prefabs = world.GetExistingSystemManaged<PrefabSystem>() ?? throw new ModUnavailable("PREFAB_SYSTEM_UNAVAILABLE");
        }

        internal static PlacementResult Read(NativeCatalog catalog, World world, WorldContextSnapshot context, PlacementQuery query)
        {
            var api = new NativePlacement(world);
            var scope = query.Scope;
            return query.Topic switch {
                PlacementQueryTopicAsset t => api.Asset(scope, Resolve(t.Ref)),
                PlacementQueryTopicRequirements t => api.Requirements(scope, Resolve(t.Ref), t.Page),
                PlacementQueryTopicParts t => api.Parts(scope, Resolve(t.Ref), t.Page),
                PlacementQueryTopicMeshes t => api.Meshes(scope, Resolve(t.Ref), t.Page),
                PlacementQueryTopicMaterials t => api.Materials(scope, Resolve(t.Ref), t.Page),
                PlacementQueryTopicInstance t => api.Instance(scope, Resolve(t.Ref)),
                PlacementQueryTopicState => api.State(scope, catalog.CurrentTicket(context)),
                PlacementQueryTopicPreview t when catalog.CurrentTicket(context) == t.Selection => api.Preview(scope, t),
                _ => throw new ModUnavailable("SELECTION_CHANGED"),
            };
        }

        private PrefabBase Registered(Entity id) =>
            NativePlacementAssets.TryGetRegistered(Entities, prefabs, id, out var asset) && asset != null
                ? asset : throw new ModUnavailable("ASSET_CHANGED");
        private int Size<T>(Entity id) where T : unmanaged, IBufferElementData =>
            Entities.TryGetBuffer<T>(id, true, out var data) ? data.Length : 0;
        private uint Version<T>(Entity id) where T : unmanaged, IBufferElementData
        {
            var handle = Entities.GetBufferTypeHandle<T>(true);
            return Entities.GetChunk(id).GetChangeVersion(ref handle);
        }
        private static ModEntity? Optional(Entity id) => id == Entity.Null ? null : Ref(id);
        private static List<ModVector> Curve(Bezier4x3 b) => new() { Vector(b.a), Vector(b.b), Vector(b.c), Vector(b.d) };
        private static float Angle(quaternion rotation)
        {
            var forward = math.forward(rotation);
            return math.degrees(math.atan2(forward.x, forward.z));
        }
        private static string? AssetName(PrefabBase prefab) => NativeTextFact.Read(() => prefab.name, 128).Value;

        private PlacementResultAsset Asset(ModScope scope, Entity id)
        {
            var prefab = Registered(id);
            var mod = NativeTextFact.Read(() => prefab.asset?.GetMeta().platformID, 16).Value;
            var info = new PlacementResultAsset {
                Kind = "asset", Scope = scope, Ref = Ref(id), Name = AssetName(prefab), Type = prefab.GetType().Name,
                Source = NativeActiveMods.IsId(mod) ? mod : null, Locked = Entities.HasEnabledComponent<Locked>(id),
                Available = NativePlacementAssets.ContentAvailable(Entities, prefabs, id, prefab),
                Networks = Size<SubNet>(id), Lanes = Size<SubLane>(id), Objects = Size<SubObject>(id), Areas = Size<SubArea>(id),
                Meshes = Size<SubMesh>(id), Requirements = Size<UnlockRequirement>(id),
                Variants = Size<PlaceholderObjectElement>(id), NativeId = NativePlacementAssets.ReadNativeId(prefabs, prefab),
            };
            if (Entities.TryGetComponent<ObjectGeometryData>(id, out var bounds)) info.Size = Vector(bounds.m_Size);
            if (Entities.TryGetComponent<PlaceableObjectData>(id, out var place))
            {
                info.Flags = place.m_Flags.ToString();
                info.Cost = place.m_ConstructionCost;
            }
            if (Entities.TryGetComponent<AssetStampData>(id, out var stamp))
            {
                info.WidthCells = stamp.m_Size.x;
                info.DepthCells = stamp.m_Size.y;
                info.Upkeep = stamp.m_UpKeepCost;
            }
            return info;
        }

        private PlacementResultRequirements Requirements(ModScope scope, Entity id, ModPage? cursor)
        {
            Registered(id);
            var rows = new List<PlacementResultRequirementsEntriesItem>();
            if (Entities.TryGetBuffer<UnlockRequirement>(id, true, out var requirements))
            foreach (var r in requirements)
            {
                var entry = new PlacementResultRequirementsEntriesItem {
                    Ref = Optional(r.m_Prefab), RequireAll = (r.m_Flags & UnlockFlags.RequireAll) != 0,
                    RequireAny = (r.m_Flags & UnlockFlags.RequireAny) != 0,
                };
                if (NativePlacementAssets.TryGetRegistered(Entities, prefabs, r.m_Prefab, out var requirement) && requirement != null)
                {
                    entry.Name = AssetName(requirement);
                    entry.Type = requirement.GetType().Name;
                    entry.Locked = Entities.HasEnabledComponent<Locked>(r.m_Prefab);
                    if (Entities.TryGetComponent<UnlockRequirementData>(r.m_Prefab, out var progress))
                        entry.Progress = progress.m_Progress;
                }
                rows.Add(entry);
            }
            var revision = Revision(rows.Select(r => $"{r.Ref?.Index}:{r.Ref?.Version}:{r.Locked}:{r.Progress}")
                .Prepend($"{Id(id)}:{Version<UnlockRequirement>(id)}"));
            var page = new Window(cursor, revision, rows.Count);
            return new PlacementResultRequirements {
                Kind = "requirements", Scope = scope, Ref = Ref(id), Offset = page.Offset, Total = rows.Count,
                Revision = revision, Next = page.Next, Entries = rows.GetRange(page.Offset, page.End - page.Offset),
            };
        }

        private PlacementResultParts Parts(ModScope scope, Entity id, ModPage? cursor)
        {
            Registered(id);
            int nets = Size<SubNet>(id), lanes = Size<SubLane>(id), objects = Size<SubObject>(id), areas = Size<SubArea>(id);
            int nodes = Size<SubAreaNode>(id);
            int total = nets + lanes + objects + areas + nodes + Size<PlaceholderObjectElement>(id);
            var revision = Revision(new[] { Id(id), $"{Version<SubNet>(id)}:{Version<SubLane>(id)}:{Version<SubObject>(id)}",
                $"{Version<SubArea>(id)}:{Version<SubAreaNode>(id)}:{Version<PlaceholderObjectElement>(id)}:{total}" });
            var page = new Window(cursor, revision, total);
            var rows = new List<Part>();
            for (int index = page.Offset; index < page.End; index++)
            {
                int i = index;
                var row = new Part { Slot = i, Geometry = new() };
                Entity member;
                if (i < nets)
                {
                    var net = Entities.GetBuffer<SubNet>(id, true)[i];
                    member = net.m_Prefab;
                    row.Type = "network";
                    row.Geometry = Curve(net.m_Curve);
                    row.Start = net.m_NodeIndex.x;
                    row.End = net.m_NodeIndex.y;
                    row.SnapStart = net.m_Snapping.x;
                    row.SnapEnd = net.m_Snapping.y;
                    row.Flags = net.m_InvertMode.ToString();
                }
                else if ((i -= nets) < lanes)
                {
                    var lane = Entities.GetBuffer<SubLane>(id, true)[i];
                    member = lane.m_Prefab;
                    row.Type = "lane";
                    row.Geometry = Curve(lane.m_Curve);
                    row.Start = lane.m_NodeIndex.x;
                    row.End = lane.m_NodeIndex.y;
                }
                else if ((i -= lanes) < objects)
                {
                    var item = Entities.GetBuffer<SubObject>(id, true)[i];
                    member = item.m_Prefab;
                    row.Type = "object";
                    row.Geometry.Add(Vector(item.m_Position));
                    row.Heading = Angle(item.m_Rotation);
                    row.Flags = item.m_Flags.ToString();
                }
                else if ((i -= objects) < areas)
                {
                    var area = Entities.GetBuffer<SubArea>(id, true)[i];
                    member = area.m_Prefab;
                    row.Type = "area";
                    row.Start = area.m_NodeRange.x;
                    row.End = area.m_NodeRange.y;
                }
                else if ((i -= areas) < nodes)
                {
                    member = Entity.Null;
                    row.Type = "areaNode";
                    row.Geometry.Add(Vector(Entities.GetBuffer<SubAreaNode>(id, true)[i].m_Position));
                }
                else
                {
                    member = Entities.GetBuffer<PlaceholderObjectElement>(id, true)[i - nodes].m_Object;
                    row.Type = "variant";
                    if (Entities.TryGetComponent<SpawnableObjectData>(member, out var variant))
                        row.Flags = variant.m_ClimateCategory.ToString();
                }
                row.Prefab = Optional(member);
                if (NativePlacementAssets.TryGetRegistered(Entities, prefabs, member, out var prefab) && prefab != null)
                    row.Name = AssetName(prefab);
                rows.Add(row);
            }
            return new PlacementResultParts {
                Kind = "parts", Scope = scope, Ref = Ref(id), Offset = page.Offset, Total = total,
                Revision = revision, Next = page.Next, Entries = rows,
            };
        }

        private PlacementResultMeshes Meshes(ModScope scope, Entity id, ModPage? cursor)
        {
            Registered(id);
            int total = Size<SubMesh>(id);
            var revision = Revision(new[] { $"{Id(id)}:{Version<SubMesh>(id)}:{total}" });
            var page = new Window(cursor, revision, total);
            var rows = new List<PlacementResultMeshesEntriesItem>();
            for (int i = page.Offset; i < page.End; i++)
            {
                var mesh = Entities.GetBuffer<SubMesh>(id, true)[i];
                var prefab = Registered(mesh.m_SubMesh);
                if (!Entities.TryGetComponent<MeshData>(mesh.m_SubMesh, out var data))
                    throw new ModUnavailable("PLACEMENT_MESH_UNAVAILABLE");
                rows.Add(new PlacementResultMeshesEntriesItem {
                    Ref = Ref(mesh.m_SubMesh), Name = AssetName(prefab), Offset = Vector(mesh.m_Position),
                    Heading = Angle(mesh.m_Rotation), Min = Vector(data.m_Bounds.min), Max = Vector(data.m_Bounds.max),
                    Flags = data.m_State.ToString(), Decal = (data.m_State & MeshFlags.Decal) != 0,
                    Layers = data.m_DecalLayer.ToString(), Priority = prefab.TryGet<DecalProperties>(out var decal) ? decal.m_RendererPriority : null,
                    Materials = prefab is RenderPrefab render ? render.materialCount : 0,
                });
            }
            return new PlacementResultMeshes {
                Kind = "meshes", Scope = scope, Ref = Ref(id), Offset = page.Offset, Total = total,
                Revision = revision, Next = page.Next, Entries = rows,
            };
        }

        private PlacementResultMaterials Materials(ModScope scope, Entity id, ModPage? cursor)
        {
            if (Registered(id) is not RenderPrefab render) throw new ModUnavailable("PLACEMENT_NOT_MESH");
            var revision = Revision(new[] { $"{Id(id)}:{render.materialCount}" });
            var page = new Window(cursor, revision, render.materialCount);
            var entries = render.surfaceAssets.Skip(page.Offset).Take(page.End - page.Offset)
                .Select((item, i) => new PlacementResultMaterialsEntriesItem {
                    Slot = page.Offset + i, Resolved = item != null,
                    Name = item == null ? null : NativeTextFact.Read(() => item.name, 128).Value,
                }).ToList();
            if (entries.Count != page.End - page.Offset) throw new ModUnavailable("PLACEMENT_MATERIALS_CHANGED");
            return new PlacementResultMaterials {
                Kind = "materials", Scope = scope, Ref = Ref(id), Offset = page.Offset, Total = render.materialCount,
                Revision = revision, Next = page.Next, Entries = entries,
            };
        }

        private PlacementResultInstance Instance(ModScope scope, Entity id)
        {
            if (!NativeEntityRead.Published(Entities, id) || !Entities.TryGetComponent<Transform>(id, out var transform) ||
                !Entities.TryGetComponent<PrefabRef>(id, out var prefab)) throw new ModUnavailable("PLACEMENT_INSTANCE_UNAVAILABLE");
            return new PlacementResultInstance {
                Kind = "instance", Scope = scope, Ref = Ref(id), Prefab = Ref(prefab.m_Prefab),
                Type = TypeOfObject(id), Position = Vector(transform.m_Position), Heading = Angle(transform.m_Rotation),
                Owner = Entities.TryGetComponent<Owner>(id, out var owner) ? Optional(owner.m_Owner) : null,
                Parent = Entities.TryGetComponent<Game.Objects.Attached>(id, out var attached) ? Optional(attached.m_Parent) : null,
                Networks = Size<Game.Net.SubNet>(id), Objects = Size<Game.Objects.SubObject>(id), Areas = Size<Game.Areas.SubArea>(id),
            };
        }
    }
}
