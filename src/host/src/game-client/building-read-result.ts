import { matchesBuildingUpgradeTarget } from './building-definition-result.ts';
import { type EntityChecks, invalidResult, requireCompleteWindow, requireSameEntity, requireWindow } from './entity-checks.ts';

export const buildingChecks = {
  'buildings.infrastructure.get'(query, result) {
    requireSameEntity(query.building, result.building);
    const { road, services } = result;
    if (road.state === 'NO_STORED_EDGE' ? road.edge !== null : road.state !== 'EDGE_UNAVAILABLE' && road.edge === null)
      throw invalidResult();
    if (services[0]?.service !== 'electricity' || services[1]?.service !== 'freshWater' || services[2]?.service !== 'sewage')
      throw invalidResult();
  },

  'buildings.service-status.get'(query, result) {
    requireSameEntity(query.building, result.building);
    if (!query.includeStorage && result.storage.length !== 0 ||
        (query.includeOccupancy === true) !== (result.occupancy !== undefined) ||
        result.storage.length === 2 && result.storage[0]?.unit === result.storage[1]?.unit ||
        result.occupancy?.length === 2 && result.occupancy[0]?.unit === result.occupancy[1]?.unit ||
        result.occupancy?.some(({ rosterCount, configuredCapacity }) =>
          [rosterCount, configuredCapacity].some(fact => (fact.value === null) === (fact.reason === null))) ||
        result.storage.some(({ amount, capacity, ratedProcessingPerDay, reportedProcessingPerDay }) =>
          [amount, capacity, ratedProcessingPerDay, reportedProcessingPerDay].some(fact => (fact.value === null) === (fact.reason === null))))
      throw invalidResult();
  },

  'buildings.service-districts.get'(query, result) {
    requireSameEntity(query.building, result.building);
    if (result.districtType !== query.districtType) throw invalidResult();
    const slots = result.totalSlots ?? 0;
    if (result.offset > slots || result.entries.length !== Math.min(16, slots - result.offset)) throw invalidResult();
    requireWindow(result, query.offset);
  },

  'districts.list'(query, result) {
    if (result.districtType !== query.districtType ||
        new Set(result.entries.map(row => row.district.index)).size !== result.entries.length ||
        result.entries.some(({ nativeLabel }) => (nativeLabel.value === null) === (nativeLabel.reason === null)))
      throw invalidResult();
    requireCompleteWindow(result, query.offset);
  },

  'buildings.garbage-transfers.get'(query, result) {
    requireSameEntity(query.building, result.building);
    if (result.fleet !== query.fleet || result.offset > result.totalSlots) throw invalidResult();
    requireWindow(result, query.offset);
    for (const entry of result.entries) {
      if (entry.kind !== 'transfer') continue;
      const owned = entry.owner.index === query.building.index && entry.owner.version === query.building.version;
      const cargoKnown = entry.cargoReason === null;
      if (owned !== (query.fleet === 'owned') ||
          cargoKnown !== (entry.loadedGarbage !== null) || cargoKnown !== (entry.plannedPickupGarbage !== null)) throw invalidResult();
    }
  },

  'buildings.upgrades.list'(query, result) {
    requireSameEntity(query.building, result.building);
    if (result.offset > result.totalSlots ||
        result.entries.some(row => (row.observedInstalled === null) !==
          (row.source === 'module' || result.installedCoverage === 'missing') ||
          row.source === 'module' && row.maxPerBuilding !== null))
      throw invalidResult();
    requireWindow(result, query.offset);
  },

  'buildings.upgrades.preflight'(query, result) {
    if (!matchesBuildingUpgradeTarget(query, result) ||
        result.fixedPose && (result.mode !== 'fixed' || Math.abs(result.fixedPose.rotation.reduce((sum, q) => sum + q * q, 0) - 1) > 0.000101) ||
        result.mode === 'module' && (result.localLimit !== 'unknown' || result.cityLimit !== 'unknown'))
      throw invalidResult();
  },

  'workplaces.get'(query, result) {
    requireSameEntity(query.building, result.building);
    if (result.kind === 'workplace') {
      if (!query.employer || result.employer.index !== query.employer.index || result.employer.version !== query.employer.version)
        throw invalidResult();
      const observedRows = Math.min(16, Math.max(0, (result.totalSlots ?? 0) - query.offset));
      if (result.entries.length !== observedRows ||
          result.entries.some(row =>
            (row.citizen === null && (row.assignedToEmployer !== null || row.inEmployerBuilding !== null || row.workerEducationLevel !== null)) ||
            (row.assignedToEmployer !== true && (row.jobEducationLevel !== null || row.workActivity !== null)) ||
            (row.workTravel !== null && row.workActivity !== 'travellingToEmployer') ||
            ((row.workActivity === 'arrivedAtEmployer' || row.workActivity === 'workingAtEmployer') && row.inEmployerBuilding !== true)))
        throw invalidResult();
    } else if (query.employer !== null) throw invalidResult();
    requireWindow(result, query.offset);
  },
} satisfies EntityChecks;
