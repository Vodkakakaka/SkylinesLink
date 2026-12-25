import { type EntityChecks, invalidResult, requireCompleteWindow, requireSameEntity } from './entity-checks.ts';

export const transportChecks = {
  'transport.lines.list'(query, result) {
    if (new Set(result.entries.map(row => row.line.index)).size !== result.entries.length)
      throw invalidResult();
    requireCompleteWindow(result, query.lineOffset);
  },

  'transport.line.waypoints.get'(query, result) {
    requireSameEntity(query.line, result.line);
    requireCompleteWindow(result, query.waypointOffset);
    for (const row of result.entries) {
      const linked = row.connectionKind !== 'notConnected' && row.connectionKind !== 'unresolved';
      if (linked !== (row.connectedEntity !== null) ||
          row.waypoint === null && (row.position !== null || row.connectionKind !== 'unresolved' ||
          row.incomingLane !== null || row.outgoingLane !== null))
        throw invalidResult();
    }
  },

  'transport.line.segments.get'(query, result) {
    requireSameEntity(query.line, result.line);
    requireCompleteWindow(result, query.segmentOffset);
    for (const { segment, startWaypoint, endWaypoint, pathState, pathSlots, pathFlags } of result.entries) {
      if (segment === null && (startWaypoint !== null || endWaypoint !== null || pathSlots !== null || pathFlags !== null) ||
          pathState !== 'unresolved' && pathFlags === null ||
          pathState === 'available' && !(pathSlots !== null && pathSlots > 0) ||
          pathState === 'empty' && pathSlots !== 0)
        throw invalidResult();
    }
  },

  'transport.segment.path.get'(query, result) {
    requireSameEntity(query.segment, result.segment);
    if (query.page !== null && result.pathRevision !== query.page.pathRevision ||
        result.pathState !== 'unresolved' && result.pathFlags === null ||
        result.pathState === 'available' && result.totalSlots === 0 ||
        result.pathState === 'empty' && result.totalSlots !== 0 ||
        result.entries.some(row => (row.targetKind === 'unresolved') !== (row.target === null)))
      throw invalidResult();
    requireCompleteWindow(result, query.page?.offset ?? 0);
  },

  'transport.stop.lines.get'(query, result) {
    requireSameEntity(query.stop, result.stop);
    requireCompleteWindow(result, query.routeOffset);
    for (const { line, waypoint, waypointSlot, reason } of result.entries) {
      const missing = reason !== null;
      if (missing !== (line === null) || missing !== (waypoint === null) || missing !== (waypointSlot === null))
        throw invalidResult();
    }
  },

  'transport.line.modes.list'(query, result) {
    const assetOffset = query.lineAssetOffset ?? 0;
    if (result.lineAssetOffset !== assetOffset) throw invalidResult();
    requireCompleteWindow(result, query.modeOffset);
    for (const row of result.entries) {
      const count = row.lineAssetCount;
      if ((row.mode === null) !== (count === null) ||
          row.registeredLinePrefab !== (count === null ? null : count > 0) ||
          row.lineAssets.length !== Math.min(Math.max(0, (count ?? 0) - assetOffset), 4) ||
          new Set(row.lineAssets.map(asset => `${asset.index}:${asset.version}`)).size !== row.lineAssets.length)
        throw invalidResult();
    }
  },

  'transport.line.vehicles.get'(query, result) {
    requireSameEntity(query.line, result.line);
    const expected = query.view === 'selection' ? 'transportVehicleSelection' : 'transportVehicles';
    if (result.kind !== expected)
      throw invalidResult();
    requireCompleteWindow(result, query.vehicleOffset);
    if (result.kind === 'transportVehicleSelection') {
      if (result.entries.some(({ primary, secondary }) => !validTransportModel(primary) || !validTransportModel(secondary)))
        throw invalidResult();
    } else {
      for (const { vehicle, model, passengerActivity, cargoActivity, reason, load, navigation } of result.entries) {
        if ((load !== undefined) !== (query.view === 'load' && vehicle !== null)) throw invalidResult();
        if (vehicle === null) {
          if (reason === null || model !== null || passengerActivity !== null || cargoActivity !== null || navigation !== null)
            throw invalidResult();
          continue;
        }
        if (reason !== null || model === null || model.state === 'unset' || !validTransportModel(model) || navigation === null)
          throw invalidResult();
        if (navigation.kind === 'observed' &&
            (navigation.pathState === null && navigation.target === null ||
             navigation.target === null && navigation.waypointSlot !== null ||
             navigation.waypointSlot === null && navigation.connectedStop !== null))
          throw invalidResult();
      }
    }
  },

  'transport.line.vehicle-options.get'(query, result) {
    requireSameEntity(query.line, result.line);
    if (result.column !== query.column || !/^[0-9a-f]{64}$/.test(result.selectionVersion) ||
        result.matchingDepots === 0 && (result.depotFuel || result.depotElectricity) ||
        result.entries.some(({ state, prefab, nativeId, passengerCapacity, cargoCapacity }) => state === 'unresolved'
          ? prefab !== null || nativeId !== null || passengerCapacity !== null || cargoCapacity !== null
          : prefab === null)) throw invalidResult();
    requireCompleteWindow(result, query.optionOffset);
  },

  'transport.line.settings.get'(query, result) {
    requireSameEntity(query.line, result.line);
    const { availability, effectiveAmount, policy } = result.ticket;
    if ((query.includeAllocation === true) !== (result.allocation !== null) ||
        result.allocation?.kind === 'observed' && result.allocation.minimum > result.allocation.maximum)
      throw invalidResult();
    if (availability === 'available' ? policy === null || effectiveAmount === null : policy !== null)
      throw invalidResult();
    if (availability === 'cargoLine' && effectiveAmount !== null) throw invalidResult();
    for (const slider of [policy, result.vehiclePolicy]) {
      if (slider && (slider.minimum > slider.maximum || (slider.active && slider.adjustment === null)))
        throw invalidResult();
    }
  },

  'transport.outside.list'(query, result) {
    if (new Set(result.entries.map(row => row.connection.index)).size !== result.entries.length ||
        result.entries.some(row => row.modes && new Set(row.modes).size !== row.modes.length)) throw invalidResult();
    requireCompleteWindow(result, query.offset);
  },

  'transport.stops.list'(query, result) {
    if (new Set(result.entries.map(row => row.stop.index)).size !== result.entries.length ||
        result.entries.some(row => (row.passenger === null) !== (row.cargo === null) || row.mode !== null && row.passenger === null))
      throw invalidResult();
    requireCompleteWindow(result, query.stopOffset);
  },

  'transport.route.preflight'(query, result) {
    if (result.lineAsset.index !== query.lineAsset.index ||
        result.lineAsset.version !== query.lineAsset.version || result.service !== query.service ||
        result.stops.length !== query.stops.length || result.stops.some((row, slot) => {
          const expected = query.stops[slot]!;
          const nextSlot = (slot + 1) % result.stops.length;
          const next = query.stops[nextSlot]!;
          return row.slot !== slot || row.stop.index !== expected.index || row.stop.version !== expected.version ||
            row.nextRepeatsStop !== (expected.index === next.index && expected.version === next.version) ||
            (row.nextDistance === null) !== (row.position === null || result.stops[nextSlot]!.position === null) ||
            row.nextMeetsMinimumDistance !== (row.nextDistance === null ? null : row.nextDistance >= result.minimumWaypointDistance);
        }))
      throw invalidResult();
  },

  'transport.taxi.stands.list'(query, result) {
    if (new Set(result.entries.map(row => row.stand.index)).size !== result.entries.length ||
        result.entries.some(row => (row.requestState === 'registered') !== (row.request !== null)))
      throw invalidResult();
    requireCompleteWindow(result, query.standOffset);
  },
} satisfies EntityChecks;

function validTransportModel(model: { state: string; prefab: object | null; nativeId: string | null }): boolean {
  return model.state === 'resolved' ? model.prefab !== null : model.prefab === null && model.nativeId === null;
}
