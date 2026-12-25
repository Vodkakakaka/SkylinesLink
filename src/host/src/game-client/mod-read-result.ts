import type { ActiveModsQuery, ActiveModsResult, AssetSearchResult } from '@skylineslink/contracts';
import { type EntityChecks, invalidResult } from './entity-checks.ts';

type Page = Exclude<ActiveModsResult | AssetSearchResult, { kind: 'unavailable' }>;

function checkScan(page: ActiveModsQuery['page'], result: Page, limit: number): void {
  const { offset, scanned, totalSlots, next, entries } = result;
  const end = offset + scanned;
  if (offset !== (page?.offset ?? 0) || scanned > limit || end > totalSlots ||
      (next ? !scanned || next.offset !== end || end === totalSlots ||
        !/^[0-9a-f]{64}$/.test(next.membership) || page && page.membership !== next.membership : end !== totalSlots))
    throw invalidResult();
  let last = offset - 1;
  for (const { slot, modId } of entries) {
    if (slot <= last || slot >= end || modId !== null && !/^[0-9]{1,16}$/.test(modId)) throw invalidResult();
    last = slot;
  }
}

type Cursor = { offset: number; revision: number } | null;

function checkRows(page: Cursor, result: {
  offset: number; total: number; revision: number; entries: readonly unknown[]; next: Cursor;
}): void {
  const { offset, total, revision, entries, next } = result;
  const end = offset + entries.length;
  if (offset !== (page?.offset ?? 0) || page && page.revision !== revision ||
      entries.length !== Math.min(6, total - offset) ||
      (next ? end >= total || next.offset !== end || next.revision !== revision : end !== total))
    throw invalidResult();
}

type Entity = { index: number; version: number };
const sameRef = (a: Entity, b: Entity): boolean => a.index === b.index && a.version === b.version;

export const modChecks = {
  'mods.nodes.get'({ topic }, result) {
    if (topic.kind !== result.kind) throw invalidResult();
    if (result.kind === 'state' &&
        (!result.active && (result.ticket || result.node) || !result.node && (result.ends || result.style) ||
         (!result.node && result.geometries.length > 0) || (!!result.node !== (result.nodeShift !== null)) ||
         (!!result.node !== (result.geometry !== null)) || new Set(result.geometries).size !== result.geometries.length ||
         result.style && !result.styles.includes(result.style))) throw invalidResult();
    if (topic.kind === 'ends' && result.kind === 'ends') {
      checkRows(topic.page, result);
      if (!sameRef(topic.node, result.node) || !/^[0-9a-f]{64}$/.test(result.digest) ||
          new Set(result.entries.map(e => e.edge.index)).size !== result.entries.length ||
          result.entries.some(e => e.minOffset > e.maxOffset ||
          e.minRotate > e.maxRotate || e.length < 0)) throw invalidResult();
    }
  },
  'mods.networks.get'({ topic }, result) {
    if (topic.kind !== result.kind) throw invalidResult();
    if (result.kind === 'state' && (!result.active && (result.mode || result.ticket || result.selection) ||
        result.ready && (!result.active || !result.manual || !result.allowed || result.anarchy))) throw invalidResult();
    if (topic.kind === 'eligible' && result.kind === 'eligible' && !sameRef(topic.ref, result.ref)) throw invalidResult();
    if (topic.kind === 'choices' && result.kind === 'choices' && topic.key !== result.key) throw invalidResult();
    if (topic.kind === 'filters' && result.kind === 'filters' && topic.field !== result.field) throw invalidResult();
    if (result.kind === 'modes' && new Set(result.entries.map(e => e.mode)).size !== result.entries.length) throw invalidResult();
    if (result.kind === 'parameters' && result.entries.some(row =>
      row.editable && !row.visible ||
      (row.handle !== null) !== ['position', 'axis', 'direction'].includes(row.type) ||
      row.handle && ((row.handle.origin !== null) !== (row.type === 'axis') ||
        (row.handle.axis !== null) !== (row.type !== 'position')))) throw invalidResult();
    if (result.kind === 'preview' && (!/^[0-9a-f]{64}$/.test(result.digest) ||
        result.ready !== (result.reason === null) || result.cost < 0 || result.ready && !result.total || result.entries.some(row =>
          row.geometry.length !== (row.type === 'edge' ? 4 : row.type === 'node' ? 1 : 0)))) throw invalidResult();
    if ('page' in topic && 'offset' in result) checkRows(topic.page, result);
  },
  'mods.lights.get'({ topic }, result) {
    if (topic.kind !== result.kind) throw invalidResult();
    if (result.kind === 'state' && !result.active && (result.ticket || result.group)) throw invalidResult();
    if (topic.kind === 'node' && result.kind === 'node' &&
        (!sameRef(topic.ref, result.ref) || result.selectable && !result.signal)) throw invalidResult();
    if ('group' in topic && (!('group' in result) || !result.group || !sameRef(topic.group, result.group)))
      throw invalidResult();
    if (result.kind === 'group' && (!/^[0-9a-f]{64}$/.test(result.digest) || !result.members || result.phases > 16))
      throw invalidResult();
    if (result.kind === 'masks' && (topic.kind !== 'masks' || topic.role !== result.role ||
        !sameRef(topic.node, result.node) || result.entries.some(e => e.car.length !== 4 || e.track.length !== 4 ||
          e.publicCar.length !== (result.role === 'lane' ? 0 : 4) ||
          e.pedestrians.length !== (result.role === 'lane' ? 1 : 2)))) throw invalidResult();
    if (result.kind === 'phases' && result.entries.some((p, i) =>
        p.index !== i + result.offset || p.minimumDuration > p.maximumDuration)) throw invalidResult();
    if ('page' in topic && 'offset' in result) checkRows(topic.page, result);
  },
  'mods.traffic.get'({ topic }, result) {
    if (topic.kind !== result.kind) throw invalidResult();
    if (result.kind === 'state' && (result.active !== !!result.mode ||
        !result.active && (result.node || result.ticket || result.allowed) ||
        result.digest && (!result.preview || !result.ticket || !result.allowed || !result.node ||
          !/^[0-9a-f]{64}$/.test(result.digest)))) throw invalidResult();
    if ('page' in topic && 'offset' in result) {
      if (!sameRef(topic.node, result.node)) throw invalidResult();
      checkRows(topic.page, result);
    }
  },
  'mods.anarchy.get'({ topic }, result) {
    if (topic.kind !== result.kind) throw invalidResult();
    if (result.kind === 'state' && (result.variance < 0 || result.step <= 0 || result.varianceStep <= 0 ||
        result.objectOptions && result.networkOptions)) throw invalidResult();
    if (result.kind === 'upgrades' && (topic.kind !== 'upgrades' || topic.channel !== result.channel ||
        !/^[0-9a-f]{64}$/.test(result.digest) || result.entries.some(e => e.enabled && !e.available))) throw invalidResult();
    if ('page' in topic && 'offset' in result) checkRows(topic.page, result);
  },
  'mods.bulldozer.get'({ topic }, result) {
    if (topic.kind !== result.kind) throw invalidResult();
    if (result.kind === 'state' && (result.active !== !!result.mode ||
        !result.active && (result.ticket || result.selected) || new Set(result.filters).size !== result.filters.length))
      throw invalidResult();
    if ('owner' in topic && (!('owner' in result) || !result.owner || !sameRef(topic.owner, result.owner))) throw invalidResult();
    if (result.kind === 'preview' && (topic.kind !== 'preview' || !sameRef(result.ref, topic.ref) ||
        !/^[0-9a-f]{64}$/.test(result.digest) || result.ready === !!result.reason || result.cost < 0 || result.refund < 0 ||
        result.suppressed > result.total || result.ready && !result.total ||
        result.entries.some(row => row.role === 'suppress' && (!row.prefab || !sameRef(row.prefab, row.ref)))))
      throw invalidResult();
    if ('page' in topic && 'offset' in result) checkRows(topic.page, result);
  },
  'mods.move.get'({ topic }, result) {
    if (topic.kind !== result.kind) throw invalidResult();
    if ('page' in topic && 'offset' in result) checkRows(topic.page, result);
    if (topic.kind === 'inspect' && result.kind === 'inspect' && !sameRef(topic.ref, result.item.ref)) throw invalidResult();
    if (topic.kind === 'search' && result.kind === 'search' && (topic.radius !== result.radius ||
        topic.center.x !== result.center.x || topic.center.z !== result.center.z)) throw invalidResult();
    if ('selection' in result && !/^[0-9a-f]{64}$/.test(result.selection)) throw invalidResult();
    if (result.kind === 'state' && (result.full < result.selected || result.ticket && !result.active ||
        (result.undo || result.redo) && !result.ticket || new Set(result.filters).size !== result.filters.length ||
        result.undo && (!result.queuedUndo || result.redo) || result.redo && !result.queuedRedo)) throw invalidResult();
    if (result.kind === 'selection' && result.entries.some(item => !item.selected)) throw invalidResult();
    if (result.kind === 'preview' && (result.ready !== (result.reason === null) ||
        !/^[0-9a-f]{64}$/.test(result.digest) || result.ready && !result.total ||
        result.entries.some(row => (row.role === 'selected') !== (row.related === null) ||
          row.related && sameRef(row.ref, row.related) || row.predicted && (!row.origin || row.role === 'connected') ||
          result.ready && row.role === 'selected' && !row.predicted))) throw invalidResult();
  },
  'mods.builder.get'({ topic }, result) {
    if (topic.kind !== result.kind) throw invalidResult();
    if ('page' in topic && 'offset' in result) checkRows(topic.page, result);
    if (topic.kind === 'inspect' && result.kind === 'inspect' && !sameRef(topic.ref, result.ref)) throw invalidResult();
    if (result.kind === 'state') {
      const held = result.ticket !== null;
      if ((held && !result.active) || held !== (result.draft !== null) ||
          held !== (result.source !== null) || held !== (result.mode !== null)) throw invalidResult();
    }
    if (topic.kind === 'options' && result.kind === 'options' && topic.lane !== result.lane) throw invalidResult();
    if (topic.kind === 'palette' && result.kind === 'palette' && topic.customOnly &&
        result.entries.some(e => !e.custom)) throw invalidResult();
    if (result.kind === 'lanes' && result.entries.some(e => e.placeholder !== (e.index === null) ||
        e.width < 0)) throw invalidResult();
    if (result.kind === 'impact') {
      const { mode, entries, total, instances, offset, source } = result;
      if (result.ready !== (result.reason === null) || instances > total ||
          (mode === 'newTemplate' && total !== 0) || (mode === 'derive' && (instances !== 1 || total < 3)) ||
          entries.some((e, i) => {
            const direct = offset + i < instances;
            return (e.role === 'direct') !== direct || (e.role === 'endpoint') !== (e.start === null) ||
              (e.start === null) !== (e.end === null) ||
              (direct && !sameRef(source, mode === 'derive' ? e.ref : e.prefab));
          })) throw invalidResult();
    }
  },
  'mods.placement.get'({ topic }, result) {
    if (topic.kind !== result.kind) throw invalidResult();
    if ('ref' in topic && 'ref' in result && !sameRef(topic.ref, result.ref)) throw invalidResult();
    if ('page' in topic && 'offset' in result) checkRows(topic.page, result);
    if (result.kind === 'asset' && (result.widthCells === null) !== (result.depthCells === null)) throw invalidResult();
    if (result.kind === 'parts' && result.entries.some(e =>
        ((e.type === 'network' || e.type === 'lane') && (e.geometry.length !== 4 || e.start === null || e.end === null)) ||
        ((e.type === 'object' || e.type === 'areaNode') && e.geometry.length !== 1))) throw invalidResult();
    if (result.kind === 'meshes' && result.entries.some(e =>
        e.min.x > e.max.x || e.min.y > e.max.y || e.min.z > e.max.z)) throw invalidResult();
    if (result.kind === 'preview' && topic.kind === 'preview' &&
        (topic.selection !== result.selection || result.ready !== (result.reason === null) ||
         result.cost < 0 || result.refund < 0 || result.ready && (!result.total || result.entries.some(e => e.error)) ||
         result.entries.some(e => e.type === 'edge' && (e.geometry.length !== 4 || !e.start || !e.end)))) throw invalidResult();
  },
  'mods.catalog.get'({ topic }, result) {
    if (topic.kind !== result.kind) throw invalidResult();
    if ('ref' in topic && (!('ref' in result) || topic.ref.index !== result.ref.index ||
        topic.ref.version !== result.ref.version || topic.nativeId !== result.nativeId)) throw invalidResult();
    if (result.kind === 'asset' && (result.canSelect !== (result.selectionReason === null) ||
        result.canSelect && (result.locked || result.available !== true) || result.selection !== null && !result.selected ||
        result.libraryIcon && result.libraryIcon.active !==
          (result.libraryIcon.resource !== null && result.libraryIcon.resource === result.icon)))
      throw invalidResult();
    if (result.kind === 'services' && result.iconPack && result.iconPack.ready !== (result.iconPack.count !== null))
      throw invalidResult();
    if (topic.kind === 'package' && (result.kind !== 'package' || topic.modId !== result.modId ||
        result.skyve?.listed === false && (result.skyve.stability !== null || result.skyve.reports !== null) ||
        result.entries.some(entry =>
          entry.modId !== null && (!/^[0-9]{1,16}$/.test(entry.modId) || entry.active === null) ||
          entry.loaded !== null && (!entry.modId || !entry.active) ||
          entry.source === 'paradox' && entry.action !== null)))
      throw invalidResult();
    if (topic.kind === 'language' && (result.kind !== 'language' || topic.key !== result.key ||
        result.differs !== (result.current !== null && result.active !== result.current))) throw invalidResult();
    if ('page' in topic && 'offset' in result) checkRows(topic.page, result);
  },
  'mods.placemaker.get'({ topic }, result) {
    if (topic.kind !== result.kind) throw invalidResult();
    if (result.kind === 'state') {
      if (result.owned !== !!result.ticket || result.owned && !result.active) throw invalidResult();
      const plan = result.plan;
      if (plan?.preview && (!result.owned || result.building || result.planning || !result.primaryEnabled ||
          result.primary !== 'Build' || !plan.ready || plan.stale || plan.empty || plan.errors ||
          plan.refused || !plan.canAfford || plan.blockReason !== null || plan.revision !== result.inputRevision ||
          plan.temporaryCost === null || plan.cost < Math.max(plan.estimate, plan.temporaryCost) ||
          result.anarchy || result.ungrouped || plan.existingBuildings || plan.clearPreview || plan.clearUnderRoads))
        throw invalidResult();
      if (result.settlement && (result.building || !result.completedBuilds || result.lastGroup !== result.settlement.groupId ||
          (result.lastGroup === null) !== (result.settlement.upkeep === null) ||
          result.settlement.reserved > result.settlement.maxCost || result.settlement.estimate > result.settlement.reserved))
        throw invalidResult();
      return;
    }
    if (!('page' in topic) || 'path' in topic && (!('path' in result) || topic.path !== result.path) ||
        topic.kind === 'options' && (result.kind !== 'options' || result.controlId !== topic.controlId) ||
        topic.kind === 'members' && (result.kind !== 'members' || result.groupId !== topic.groupId)) throw invalidResult();
    if (topic.kind === 'networks' && (result.kind !== 'networks' || result.revision !== topic.build ||
        result.entries.some(e => e.linked && !e.published) ||
        new Set(result.entries.map(e => e.ref.index)).size !== result.entries.length)) throw invalidResult();
    checkRows(topic.page, result);
  },
  'mods.active.list'(query, result) {
    checkScan(query.page, result, 6);
    const ids = result.entries.map(entry => entry.modId);
    if (ids.length !== result.scanned || ids.some((id, i) => i > 0 && id <= ids[i - 1]!)) throw invalidResult();
  },
  'assets.search'(query, result) {
    checkScan(query.page, result, 512);
    const indexed = query.source === 'findIt' || query.category !== null || query.favoritesOnly;
    const category = query.category?.toLowerCase();
    const favorites = query.favoritesOnly || category === 'favorite';
    if (result.unavailableSlots + result.entries.length > result.scanned || indexed && !result.findItReady)
      throw invalidResult();
    for (const row of result.entries) {
      if (query.modId !== null && row.modId !== query.modId || query.source === 'subscriptions' && !row.modId ||
          indexed && !row.findIt || !result.findItReady && row.findIt || favorites && !row.findIt?.favorite ||
          category && category !== 'any' && category !== 'favorite' &&
            ![row.findIt?.category, row.findIt?.subCategory].some(s => s?.toLowerCase() === category))
        throw invalidResult();
    }
  },
} satisfies EntityChecks;
