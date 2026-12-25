import { type EntityChecks, invalidResult, requireSameEntity, requireWindow } from './entity-checks.ts';

export const cityChecks = {
  'city.demographics.get'(_query, result) {
    if (!(result.residents || result.housing || result.jobsByEducation))
      throw invalidResult();
  },

  'city.policies.get'(requested, result) {
    if (result.offset !== requested.offset ||
        (requested.district ? result.district?.index !== requested.district.index ||
          result.district.version !== requested.district.version : result.district !== null) ||
        result.nextOffset !== null && (result.policies.length === 0 || result.nextOffset !== result.offset + result.policies.length))
      throw invalidResult();
  },

  'economy.budget.get': null,

  'economy.loan.get'(query, result) {
    if (result.offer?.targetPrincipal !== query.targetPrincipal ||
        (result.offer && result.offer.principalChange !== result.offer.quoted.principal - result.current.principal)) throw invalidResult();
  },

  'economy.parking.get'(query, result) {
    const target = query.parkingTarget;
    if (result.parkingTarget.kind !== target.kind ||
        result.parkingTarget.index !== target.index || result.parkingTarget.version !== target.version) throw invalidResult();
    const locations = new Set<string>();
    let lanes = 0;
    for (const row of result.groups) {
      const count = row.observedLanes + row.closedLanes + row.pendingLanes;
      if (count === 0 || locations.has(row.location) || (row.location === 'facility') !== (target.kind === 'facility') ||
          (row.minFee === null) !== (row.observedLanes === 0) || (row.maxFee === null) !== (row.observedLanes === 0) ||
          (row.feeSource === null) !== (row.observedLanes === 0) ||
          row.minFee !== null && row.maxFee !== null && row.minFee > row.maxFee) throw invalidResult();
      lanes += count;
      locations.add(row.location);
    }
    if (lanes > 1024) throw invalidResult();
  },

  'economy.services.get'(query, result) {
    const target = query.servicePrefab;
    if (target ? result.services.length !== 1 || result.services[0]!.servicePrefab.index !== target.index ||
        result.services[0]!.servicePrefab.version !== target.version : result.fees !== null) throw invalidResult();
  },

  'economy.taxes.get': null,

  'utilities.overview.get'(_query, result) {
    if (!(result.electricity || result.electricityTrade || result.water || result.waterTrade))
      throw invalidResult();
  },

  'utilities.edge.get'(query, result) {
    const electricity = query.service === 'electricity';
    if (result.service !== query.service ||
        result.edge.index !== query.edge.index || result.edge.version !== query.edge.version ||
        result.unit !== (electricity ? 'kW' : 'm3PerGameMonth') ||
        (result.atStart === null) !== (result.atEnd === null) ||
        result.atStart?.kind === 'observed' && result.startNode === null || result.atEnd?.kind === 'observed' && result.endNode === null)
      throw invalidResult();
    for (const port of [result.atStart, result.atEnd]) {
      if (port?.kind !== 'observed') continue;
      if (!electricity && (!Number.isInteger(port.flow) || !Number.isInteger(port.capacity)) ||
          port.flags.some((flag, index, flags) => flags.indexOf(flag) !== index || flag !== 'disconnected' &&
            (electricity ? flag !== 'bottleneck' && flag !== 'beyondBottleneck' :
              flag !== (query.service === 'freshWater' ? 'waterShortage' : 'sewageBackup'))))
        throw invalidResult();
    }
  },

  'utilities.facility.get'(query, result) {
    if (result.facility.index !== query.facility.index ||
        result.facility.version !== query.facility.version ||
        new Set(result.equipment.map(row => row.kind === 'unavailable' ? row.equipment : row.kind)).size !== result.equipment.length)
      throw invalidResult();
  },

  'utilities.outside.list'(query, result) {
    const water = query.outsideNetwork === 'water';
    if (result.outsideNetwork !== query.outsideNetwork ||
        result.unit !== (water ? 'm3PerGameMonth' : 'kW') ||
        result.nextAfterNodeIndex !== null && (result.nodes.length !== 16 || result.nodes[15]?.node.index !== result.nextAfterNodeIndex))
      throw invalidResult();
    let last = query.afterNodeIndex ?? 0;
    for (const row of result.nodes) {
      if (row.node.index <= last || row.flows.length !== (water ? 3 : 2) ||
          row.flows[0]?.direction !== 'import' || row.flows[1]?.direction !== 'export' ||
          water && row.flows[2]?.direction !== 'sewageExport' ||
          row.flows.some(({ flow, reason }) => (flow === null) === (reason === null) || water && flow !== null && !Number.isInteger(flow)))
        throw invalidResult();
      last = row.node.index;
    }
  },

  'industry.resources.get'(query, result) {
    if (query.resourceName !== null && (result.resources.length !== 1 || result.resources[0]?.resourceName !== query.resourceName) ||
        new Set(result.resources.map(row => row.resourceName)).size !== result.resources.length)
      throw invalidResult();
  },

  'industry.company.get'(query, result) {
    requireSameEntity(query.building, result.building);
    requireSameEntity(query.company, result.company);
    if ((result.activity === 'extraction' ? result.materialAvailabilityFactor !== null : result.lastExtractorDailyEquivalent !== null)) throw invalidResult();
  },

  'industry.supply.get'(query, result) {
    requireSameEntity(query.building, result.building);
    requireSameEntity(query.company, result.company);
    const { offset, queuedSlots, vehicleSlots, queuedTrips, buyingTrucks, purchaseSearch } = result;
    const queueNext = checkPage(queuedSlots, queuedTrips);
    const fleetNext = checkPage(vehicleSlots, buyingTrucks);
    if (offset > Math.max(queuedSlots ?? 0, vehicleSlots ?? 0) || result.nextOffset !== (queueNext ?? fleetNext) ||
        (result.lastSeller == null && result.lastSellerBuilding != null) ||
        (purchaseSearch?.candidateSeller != null && purchaseSearch.pathState !== 'noFailureFlag') ||
        (purchaseSearch?.candidateSeller == null && purchaseSearch?.candidateBuilding != null) ||
        queuedTrips.some(row => row.seller == null && row.sellerBuilding != null) ||
        buyingTrucks.some(row => (row.cargoReason != null && row.cargo.length > 0) ||
          new Set(row.cargo.map(cargo => cargo.resourceName)).size !== row.cargo.length ||
          ((row.returning || row.cancelled) && row.cargo.some(cargo => cargo.plannedPickup > 0)))) throw invalidResult();

    function checkPage(totalSlots: number | null, entries: readonly { slot: number }[]) {
      const nextOffset = totalSlots != null && offset + 16 < totalSlots ? offset + 16 : null;
      requireWindow({ offset, totalSlots, entries, nextOffset }, query.offset);
      return nextOffset;
    }
  },
} satisfies EntityChecks;
