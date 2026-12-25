import { readdirSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { registerModOperations } from './mod-operations.mjs';

const ref = name => ({ $ref: '#/$defs/' + name });
const nullable = schema => ({ anyOf: [schema, { type: 'null' }] });
const closedObject = properties => ({
  type: 'object', properties, required: Object.keys(properties), additionalProperties: false,
});
const byte = { type: 'integer', minimum: 0, maximum: 255 };
const lineColor = closedObject({ red: byte, green: byte, blue: byte, alpha: byte });

// Keep the full receipt schemas portable and their accepted objects identical.
// Live branches can group their local fields together. History records retain
// their checkpoint field order because those structures are checked together.
function shareReceiptFields(schema, receipts, name, fields, template) {
  const group = entries => ({ properties: Object.fromEntries(entries), required: entries.map(([field]) => field) });
  const common = group(fields.map(field => [field, template.properties[field]]));
  schema.$defs[name] = common;
  for (const [key, receipt] of Object.entries(receipts)) {
    if (receipt.type !== 'object' || receipt.additionalProperties !== false ||
        Object.keys(receipt).length !== 4) continue;
    const entries = Object.entries(receipt.properties);
    if (Object.keys(receipt.properties).join() !== receipt.required.join()) continue;
    // Live receipts may place the source context after the target. Keep all common
    // fields in one group without changing the serialized order of checkpoint data.
    const properties = Array.isArray(receipts)
      ? [...entries.filter(([field]) => fields.includes(field)), ...entries.filter(([field]) => !fields.includes(field))]
      : entries;
    const keys = properties.map(([field]) => field);
    const start = keys.indexOf(fields[0]);
    if (start < 0 || !fields.every((field, i) => keys[start + i] === field)) continue;
    if (JSON.stringify(common) !== JSON.stringify(group(properties.slice(start, start + fields.length)))) continue;
    const before = properties.slice(0, start), after = properties.slice(start + fields.length);
    if (before.length === 0 && after.length === 0) continue;
    const constraints = Array.isArray(receipts)
      ? [group([...before, ...after]), ref(name)]
      : [...(before.length ? [group(before)] : []), ref(name), ...(after.length ? [group(after)] : [])];
    receipts[key] = { type: 'object', allOf: constraints, unevaluatedProperties: false };
  }
}

// Every branch already closes the same object. Apply that rule once to the selected branch.
function shareClosedUnion(schema) {
  if (Object.keys(schema).length !== 1 || !Array.isArray(schema.oneOf))
    throw new Error('Expected an object union for the operation lookup.');
  return { type: 'object', oneOf: schema.oneOf.map(branch => {
    const { type, additionalProperties, unevaluatedProperties, ...fields } = branch;
    const closed = Object.hasOwn(fields, 'allOf')
      ? unevaluatedProperties === false && additionalProperties === undefined
      : additionalProperties === false && unevaluatedProperties === undefined;
    if (type !== 'object' || !closed) throw new Error('Expected a closed operation receipt.');
    return fields;
  }), unevaluatedProperties: false };
}

// The checkpoint and public lookup share the durable mutation definitions.
function addMutationHistory(checkpoint, lookup, journal, stem, definitionsFromCommand = ['ServiceBuilding']) {
  const type = stem[0].toUpperCase() + stem.slice(1);
  const commandType = type + 'Command', receiptType = type + 'Receipt', recordType = type + 'Record';
  const records = stem + 'Records';
  const terminal = journal.properties.entry.oneOf.find(entry => entry.properties.kind.const === stem + 'Terminal');
  const { kind, operationId, ...receipt } = terminal.properties;
  const definitions = {
    ...Object.fromEntries(definitionsFromCommand.map(name => [name, journal.$defs[name]])),
    [commandType]: journal.$defs[commandType],
    [receiptType]: closedObject(receipt),
    [recordType]: closedObject({
      terminalSequence: journal.$defs.PositiveSafeInteger,
      operationId,
      submissionKey: ref('SubmissionKey'),
      sourceContext: ref('HistoryContext'),
      target: ref(commandType),
      receipt: ref(receiptType),
    }),
  };
  const record = ref(recordType);
  const recordKind = { type: 'string', const: stem + 'Found' };
  Object.assign(checkpoint.$defs, definitions);
  checkpoint.properties[records] = { type: 'array', items: record, minItems: 1, maxItems: 32 };

  Object.assign(lookup.$defs, definitions);
  const history = lookup.properties.result.oneOf.find(branch => branch.properties.kind.const === 'history');
  history.properties.lookup.oneOf.push(closedObject({ kind: recordKind, record }));
  lookup.$defs.LiveLookup.oneOf.push(closedObject({
    kind: recordKind, operationId: ref('Id'), originInstanceId: ref('Id'),
    state: ref('MutationState'), mayHaveApplied: { type: 'boolean' }, durability: ref('Durability'),
    target: ref(commandType), receipt: nullable(ref(receiptType)),
    sourceContext: ref('HistoryContext'),
  }));
}

// Both lists use the same continuation rule. A filtered page advances by
// inspected slots, including non-matches and unavailable registrations.
function registerContentSearch(register, source) {
  const scope = source.$defs.Scope;
  const count = { type: 'integer', minimum: 0, maximum: 2147483647 };
  const text = maxLength => ({ type: 'string', minLength: 1, maxLength });
  const id = text(16);
  const cursor = nullable(closedObject({
    offset: { ...count, minimum: 1 },
    membership: { type: 'string', minLength: 64, maxLength: 64 },
  }));
  function list(stem, kind, description, filters, maxItems, entry, status, revision = 1) {
    const doc = (part, fields) => register({
      name: stem + '-' + part,
      schema: { $schema: source.$schema, $id: 'urn:skylineslink:contract:' + stem + '-' + part + ':' + revision, description, ...fields },
    });
    doc('query', closedObject({ scope, ...filters, page: cursor }));
    doc('result', { oneOf: [
      closedObject({ kind: { type: 'string', const: kind }, scope, ...status,
        offset: count, scanned: count, totalSlots: count, next: cursor,
        entries: { type: 'array', maxItems, items: closedObject({ slot: count, ...entry }) },
      }),
      closedObject({ kind: { type: 'string', const: 'unavailable' }, reason: text(64) }),
    ] });
  }
  list('active-mods', 'activeMods', '当前游戏数据源中的活跃包。区分包修订、作者版本和实载程序集。无代码实例的内容包可按包 ID 搜索资产或查询参考存档。', {}, 6, {
    modId: id, name: nullable(text(128)), revision: nullable(text(32)), version: nullable(text(64)),
    assemblies: { type: 'array', maxItems: 4, items: closedObject({
      name: text(96), version: nullable(text(64)), instances: count, loadError: { type: 'boolean' },
    }) }, moreAssemblies: { type: 'boolean' },
  }, { initialized: { type: 'boolean' }, restartRequired: { type: 'boolean' } });
  list('asset-search', 'assetSearch', '按包、名称或 Find It 分类搜索当前加载的预制件。起始页传 null，空页也沿 next 续读。原生目录不代表能独立放置。', {
    source: { type: 'string', enum: ['subscriptions', 'all', 'findIt'] },
    modId: nullable(id), text: nullable(text(96)), category: nullable(text(80)), favoritesOnly: { type: 'boolean' },
  }, 6, {
    ref: source.$defs.EntityRef, nativeId: nullable(text(512)), name: nullable(text(128)), modId: nullable(id),
    prefabType: text(96), itemKind: { type: 'string', enum: ['building', 'upgrade', 'road', 'network',
      'assetStamp', 'decal', 'object', 'growable', 'zone', 'mesh', 'other'] },
    locked: { type: 'boolean' }, contentAvailable: nullable({ type: 'boolean' }),
    lotCells: nullable(closedObject({ width: count, depth: count })),
    findIt: nullable(closedObject({
      name: nullable(text(128)), category: nullable(text(80)), subCategory: nullable(text(80)),
      favorite: { type: 'boolean' },
    })),
  }, { findItReady: { type: 'boolean' }, unavailableSlots: count }, 2);
}

// The game keeps content prerequisites and the author's recorded mod list separately.
function registerReferenceRead(register, list) {
  const doc = (part, fields) => register({
    name: 'reference-save-' + part,
    schema: { $schema: list.$schema, $id: 'urn:skylineslink:contract:reference-save-' + part + ':1', ...fields },
  });
  const text = maxLength => ({ type: 'string', minLength: 1, maxLength });
  const count = { type: 'integer', minimum: 0, maximum: 2147483647 };
  const source = {
    scope: list.$defs.Scope, metadataAssetId: list.$defs.Entry.properties.metadataAssetId,
    candidateVersion: { ...text(64), minLength: 64 }, offset: count,
  };
  const choice = (...values) => ({ type: 'string', enum: values });
  doc('query', closedObject(source));
  const row = closedObject({
    kind: choice('content', 'recordedMod'), name: nullable(text(128)), version: nullable(text(32)),
    status: choice('available', 'unavailable', 'exact', 'nameMatch', 'versionChanged', 'notLoaded', 'ambiguous', 'unknown'),
    activeModId: nullable(text(16)), activeVersion: nullable(text(32)),
  });
  doc('result', { oneOf: [
    closedObject({
      kind: { type: 'string', const: 'reference' }, ...source, cityId: list.$defs.Entry.properties.cityId,
      sourceModId: nullable(text(16)), locked: { type: 'boolean' },
      contentCount: count, recordedModCount: count, nextOffset: nullable(count),
      entries: { type: 'array', maxItems: 12, items: row },
    }),
    closedObject({ kind: { type: 'string', const: 'unavailable' }, reason: text(64) }),
  ] });
}

export function readContractSchemas(directory) {
  const schemas = new Map(readdirSync(directory).filter(file => file.endsWith('.json')).map(file =>
    [file.slice(0, -5), JSON.parse(readFileSync(path.join(directory, file), 'utf8'))]));
  const currentCheckpoint = structuredClone(schemas.get('operation-history-checkpoint-v21'));
  const operationLookup = structuredClone(schemas.get('operation-lookup-v26'));
  const policyJournal = schemas.get('operation-journal-record-v29');
  function register({ name, schema }) {
    if (schemas.has(name)) throw new Error('Duplicate contract source: ' + name);
    schemas.set(name, schema);
  }
  addMutationHistory(currentCheckpoint, operationLookup, policyJournal, 'buildingServicePolicy');

  const district = schemas.get('building-service-district-set-query');
  const districtJournal = structuredClone(policyJournal);
  districtJournal.$id = 'urn:skylineslink:contract:operation-journal-record:30';
  districtJournal.description = '记录设施地区改配的受理、提交意图与终态。';
  delete districtJournal.$defs.BuildingServicePolicyCommand;
  districtJournal.$defs.BuildingServiceDistrictCommand = district.$defs.BuildingServiceDistrictCommand;
  districtJournal.$defs.ServiceBuilding = district.$defs.ServiceBuilding;
  for (const entry of districtJournal.properties.entry.oneOf) {
    if (entry.properties.target) entry.properties.target = ref('BuildingServiceDistrictCommand');
    else entry.properties.kind.const = 'buildingServiceDistrictTerminal';
  }
  register({ name: 'operation-journal-record-v30', schema: districtJournal });
  addMutationHistory(currentCheckpoint, operationLookup, districtJournal, 'buildingServiceDistrict');
  function settingJournal(input, revision, stem, command, entity, value, description) {
    const query = schemas.get(input);
    const journal = structuredClone(policyJournal);
    journal.$id = 'urn:skylineslink:contract:operation-journal-record:' + revision;
    journal.description = description;
    delete journal.$defs.BuildingServicePolicyCommand;
    delete journal.$defs.ServiceBuilding;
    for (const name of entity ? [entity, value, command] : [value, command]) journal.$defs[name] = query.$defs[name];
    for (const entry of journal.properties.entry.oneOf) {
      if (entry.properties.target) entry.properties.target = ref(command);
      else {
        entry.properties.kind.const = stem + 'Terminal';
        entry.properties.observed = nullable(ref(value));
      }
    }
    register({ name: 'operation-journal-record-v' + revision, schema: journal });
    return journal;
  }
  const fareJournal = settingJournal('transport-line-fare-set-query', 31, 'transportLineFare',
    'TransportLineFareCommand', 'FareLine', 'FareAmount', '记录同一客运线路票价配置的受理、提交意图与终态。');
  addMutationHistory(currentCheckpoint, operationLookup, fareJournal, 'transportLineFare', ['FareLine', 'FareAmount']);
  const selection = schemas.get('transport-line-vehicle-selection-set-query');
  const selectionJournal = structuredClone(fareJournal);
  selectionJournal.$id = 'urn:skylineslink:contract:operation-journal-record:32';
  selectionJournal.description = '记录同一线路单栏车型选择的受理、提交意图与终态。';
  for (const name of ['FareLine', 'FareAmount', 'TransportLineFareCommand']) delete selectionJournal.$defs[name];
  const modelDefinitions = ['TransportVehicleEntityRef', 'TransportVehicleSelectionVersion'];
  for (const name of [...modelDefinitions, 'TransportVehicleSelectionCommand']) selectionJournal.$defs[name] = selection.$defs[name];
  for (const entry of selectionJournal.properties.entry.oneOf) {
    if (entry.properties.target) entry.properties.target = ref('TransportVehicleSelectionCommand');
    else {
      entry.properties.kind.const = 'transportVehicleSelectionTerminal';
      entry.properties.observed = nullable(ref('TransportVehicleSelectionVersion'));
    }
  }
  register({ name: 'operation-journal-record-v32', schema: selectionJournal });
  addMutationHistory(currentCheckpoint, operationLookup, selectionJournal, 'transportVehicleSelection', modelDefinitions);

  const service = schemas.get('transport-line-service-set-query');
  const serviceJournal = structuredClone(policyJournal);
  serviceJournal.$id = 'urn:skylineslink:contract:operation-journal-record:33';
  serviceJournal.description = '记录线路启停或时段配置的受理、提交意图与终态。';
  delete serviceJournal.$defs.BuildingServicePolicyCommand;
  delete serviceJournal.$defs.ServiceBuilding;
  const serviceDefinitions = ['LineServiceEntityRef', 'LineServiceState'];
  for (const name of [...serviceDefinitions, 'TransportLineServiceCommand']) serviceJournal.$defs[name] = service.$defs[name];
  for (const entry of serviceJournal.properties.entry.oneOf) {
    if (entry.properties.target) entry.properties.target = ref('TransportLineServiceCommand');
    else {
      entry.properties.kind.const = 'transportLineServiceTerminal';
      entry.properties.observed = nullable(ref('LineServiceState'));
    }
  }
  register({ name: 'operation-journal-record-v33', schema: serviceJournal });
  addMutationHistory(currentCheckpoint, operationLookup, serviceJournal, 'transportLineService', serviceDefinitions);

  const vehicleCountJournal = settingJournal('transport-line-vehicle-count-set-query', 34, 'transportLineVehicleCount',
    'TransportLineVehicleCountCommand', 'VehicleCountLine', 'VehicleCount', '记录线路配置车辆数的受理、提交意图与终态。');
  addMutationHistory(currentCheckpoint, operationLookup, vehicleCountJournal, 'transportLineVehicleCount', ['VehicleCountLine', 'VehicleCount']);

  const deleteQuery = schemas.get('transport-line-delete-query');
  const deleteJournal = structuredClone(policyJournal);
  deleteJournal.$id = 'urn:skylineslink:contract:operation-journal-record:35';
  deleteJournal.description = '记录明确删线的受理、提交意图及清理回执。';
  delete deleteJournal.$defs.BuildingServicePolicyCommand;
  delete deleteJournal.$defs.ServiceBuilding;
  const deletionCount = { type: 'integer', minimum: 0, maximum: 8192 };
  Object.assign(deleteJournal.$defs, {
    LineToDelete: deleteQuery.$defs.LineToDelete,
    TransportLineDeleteCommand: deleteQuery.$defs.TransportLineDeleteCommand,
    LineDeleteObservation: closedObject({
      lineRemoved: { type: 'boolean' },
      waypointsRemaining: deletionCount,
      segmentsRemaining: deletionCount,
      stopsMissing: deletionCount,
      lineLinksRemaining: deletionCount,
      otherLinksMissing: deletionCount,
    }),
  });
  for (const entry of deleteJournal.properties.entry.oneOf) {
    if (entry.properties.target) entry.properties.target = ref('TransportLineDeleteCommand');
    else {
      entry.properties.kind.const = 'transportLineDeleteTerminal';
      entry.properties.observed = nullable(ref('LineDeleteObservation'));
    }
  }
  register({ name: 'operation-journal-record-v35', schema: deleteJournal });
  addMutationHistory(currentCheckpoint, operationLookup, deleteJournal, 'transportLineDelete', ['LineToDelete', 'LineDeleteObservation']);

  const colorQuery = structuredClone(deleteQuery);
  colorQuery.$id = 'urn:skylineslink:contract:transport-line-color-set-query:1';
  colorQuery.description = '设置一条当前线路的原生颜色，提交原颜色和目标颜色。';
  colorQuery.properties.target = ref('TransportLineColorCommand');
  colorQuery.$defs.TransportLineColorCommand = closedObject({
    line: ref('LineToColor'), expected: ref('LineColor'), desired: ref('LineColor'),
  });
  colorQuery.$defs.LineToColor = colorQuery.$defs.LineToDelete;
  colorQuery.$defs.LineColor = lineColor;
  delete colorQuery.$defs.LineToDelete;
  delete colorQuery.$defs.TransportLineDeleteCommand;
  register({ name: 'transport-line-color-set-query', schema: colorQuery });

  const colorJournal = structuredClone(deleteJournal);
  colorJournal.$id = 'urn:skylineslink:contract:operation-journal-record:36';
  colorJournal.description = '记录线路颜色提交和原生颜色回读。';
  const colorDefinitions = ['LineToColor', 'LineColor', 'LineColorObservation'];
  delete colorJournal.$defs.LineToDelete;
  delete colorJournal.$defs.TransportLineDeleteCommand;
  delete colorJournal.$defs.LineDeleteObservation;
  const fleetCount = nullable({ type: 'integer', minimum: 0, maximum: 1024 });
  Object.assign(colorJournal.$defs, {
    LineToColor: colorQuery.$defs.LineToColor,
    TransportLineColorCommand: colorQuery.$defs.TransportLineColorCommand,
    LineColor: lineColor,
    LineColorObservation: closedObject({
      color: ref('LineColor'), registeredVehicles: fleetCount, matchingVehicles: fleetCount,
    }),
  });
  for (const entry of colorJournal.properties.entry.oneOf) {
    if (entry.properties.target) entry.properties.target = ref('TransportLineColorCommand');
    else {
      entry.properties.kind.const = 'transportLineColorTerminal';
      entry.properties.observed = nullable(ref('LineColorObservation'));
    }
  }
  register({ name: 'operation-journal-record-v36', schema: colorJournal });
  addMutationHistory(currentCheckpoint, operationLookup, colorJournal, 'transportLineColor', colorDefinitions);
  const taxQuery = schemas.get('economy-tax-set-query');
  const taxJournal = structuredClone(policyJournal);
  taxJournal.$id = 'urn:skylineslink:contract:operation-journal-record:37';
  taxJournal.description = '记录一项税率调整的提交身份、原值与实际税率回读。';
  delete taxJournal.$defs.BuildingServicePolicyCommand;
  delete taxJournal.$defs.ServiceBuilding;
  const taxDefinitions = ['EconomyTaxPercent', 'EconomyTaxResourceRates', 'EconomyTaxObservation'];
  const taxPercent = ref('EconomyTaxPercent');
  const ratesByResource = { type: 'array', maxItems: 64, items: nullable(taxPercent),
    description: '顺序与 resourceNames 对应，null 表示该产品不在此税区。' };
  Object.assign(taxJournal.$defs, {
    EconomyTaxCommand: taxQuery.$defs.EconomyTaxCommand,
    EconomyTaxPercent: taxQuery.$defs.EconomyTaxPercent,
    EconomyTaxResourceRates: ratesByResource,
    EconomyTaxObservation: closedObject({
      selectedPercent: taxPercent, cityPercent: taxPercent,
      residentialPercent: taxPercent, commercialPercent: taxPercent,
      industrialPercent: taxPercent, officePercent: taxPercent,
      residentialByEducation: { type: 'array', minItems: 5, maxItems: 5, items: taxPercent },
      resourceNames: { type: 'array', maxItems: 64, items: { type: 'string', minLength: 1, maxLength: 80 } },
      commercialByResource: ref('EconomyTaxResourceRates'),
      industrialByResource: ref('EconomyTaxResourceRates'),
      officeByResource: ref('EconomyTaxResourceRates'),
    }),
  });
  for (const entry of taxJournal.properties.entry.oneOf) {
    if (entry.properties.target) entry.properties.target = ref('EconomyTaxCommand');
    else {
      entry.properties.kind.const = 'economyTaxTerminal';
      entry.properties.observed = nullable(ref('EconomyTaxObservation'));
    }
  }
  register({ name: 'operation-journal-record-v37', schema: taxJournal });
  addMutationHistory(currentCheckpoint, operationLookup, taxJournal, 'economyTax', taxDefinitions);

  const feeJournal = settingJournal('economy-service-fee-set-query', 38, 'economyServiceFee',
    'EconomyServiceFeeCommand', 'EconomyServiceReference', 'EconomyServiceFeeRate', '记录当前城市的一项服务费配置及实际回读。');
  addMutationHistory(currentCheckpoint, operationLookup, feeJournal, 'economyServiceFee',
    ['EconomyServiceReference', 'EconomyServiceFeeRate']);

  const loanJournal = settingJournal('economy-loan-set-query', 39, 'economyLoan',
    'EconomyLoanCommand', null, 'EconomyLoanPrincipal', '记录当前城市的贷款本金目标、提交及原生回读。');
  addMutationHistory(currentCheckpoint, operationLookup, loanJournal, 'economyLoan', ['EconomyLoanPrincipal']);

  const budgetJournal = settingJournal('economy-service-budget-set-query', 40, 'economyServiceBudget',
    'EconomyServiceBudgetCommand', 'EconomyServiceReference', 'EconomyServiceBudgetPercent',
    '记录一项公共服务预算百分比及实际回读。');
  addMutationHistory(currentCheckpoint, operationLookup, budgetJournal, 'economyServiceBudget',
    ['EconomyServiceReference', 'EconomyServiceBudgetPercent']);

  settingJournal('city-policy-set-query', 41, 'cityPolicy',
    'CityPolicyCommand', 'CityPolicyReference', 'CityPolicyState', '记录全城政策的原值、原生提交与实际回读。');
  const cityPolicyJournal = settingJournal('city-policy-set-query-v2', 42, 'cityPolicy',
    'CityPolicyCommand', 'CityPolicyReference', 'CityPolicyState', '记录全城或确切地区政策的原值、原生提交与实际回读。');
  addMutationHistory(currentCheckpoint, operationLookup, cityPolicyJournal, 'cityPolicy', ['CityPolicyReference', 'CityPolicyState']);

  // Provider commands have separate, closed tool schemas. History retains the bounded
  // target and identity of the complete intent, never an executable third-party payload.
  const modJournal = structuredClone(policyJournal);
  modJournal.$id = 'urn:skylineslink:contract:operation-journal-record:43';
  modJournal.description = '记录模组动作的目标、完整命令摘要和已观察到的结果。';
  delete modJournal.$defs.BuildingServicePolicyCommand;
  delete modJournal.$defs.ServiceBuilding;
  const reference = { type: 'string', minLength: 1, maxLength: 160 };
  modJournal.$defs.ModActionCommand = closedObject({
    action: { type: 'string', minLength: 1, maxLength: 64 }, subject: reference,
    parametersSha256: { type: 'string', minLength: 64, maxLength: 64 },
  });
  modJournal.$defs.ModActionObservation = closedObject({
    result: { type: 'string', enum: ['prepared', 'changed', 'unchanged', 'cancelled', 'partial', 'requested'] },
    reference: nullable(reference),
    affected: nullable({ type: 'integer', minimum: 0, maximum: 2147483647 }),
  });
  for (const entry of modJournal.properties.entry.oneOf) {
    if (entry.properties.target) entry.properties.target = ref('ModActionCommand');
    else {
      entry.properties.kind.const = 'modActionTerminal';
      entry.properties.observed = nullable(ref('ModActionObservation'));
    }
  }
  register({ name: 'operation-journal-record-v43', schema: modJournal });
  addMutationHistory(currentCheckpoint, operationLookup, modJournal, 'modAction', ['ModActionObservation']);

  currentCheckpoint.$id = 'urn:skylineslink:contract:operation-history-checkpoint:37';
  currentCheckpoint.description = '当前混合检查点。未出现的记录类别省略，只发布已确认的操作和任务事实。';
  currentCheckpoint.required = ['base'];
  for (const [name, field] of Object.entries(currentCheckpoint.properties)) {
    if (name === 'base') continue;
    if (field.type !== 'array') throw new Error('Unexpected checkpoint field: ' + name);
    field.minItems = 1;
  }
  register({ name: 'operation-history-checkpoint-v37', schema: currentCheckpoint });

  const lookupDefinitions = structuredClone(operationLookup.$defs);
  operationLookup.$defs = lookupDefinitions;
  const liveReceipts = lookupDefinitions.LiveLookup.oneOf;
  const liveIdentity = ['operationId', 'originInstanceId', 'state', 'mayHaveApplied', 'durability'];
  shareReceiptFields(operationLookup, liveReceipts, 'LiveReceiptIdentity', [...liveIdentity, 'sourceContext'], liveReceipts.at(-1));
  const saveLookup = liveReceipts.find(branch => branch.properties?.kind.const === 'saveFound');
  shareReceiptFields(operationLookup, liveReceipts, 'LiveSaveIdentity', liveIdentity, saveLookup);
  shareReceiptFields(operationLookup, lookupDefinitions, 'HistoryReceiptIdentity',
    ['terminalSequence', 'operationId', 'submissionKey', 'sourceContext'], lookupDefinitions.EconomyTaxRecord);
  shareReceiptFields(operationLookup, lookupDefinitions, 'EarlyMutationIdentity',
    ['terminalSequence', 'operationId', 'submissionKey', 'sourceContext'], lookupDefinitions.ObjectNameChangeRecord);
  shareReceiptFields(operationLookup, lookupDefinitions, 'EarlySimulationIdentity',
    ['terminalSequence', 'submissionKey', 'operationId', 'sourceContext'], lookupDefinitions.SimulationSpeedRecord);
  shareReceiptFields(operationLookup, lookupDefinitions, 'HistorySaveIdentity',
    ['terminalSequence', 'submissionKey', 'operationId', 'sourceContext'], lookupDefinitions.Saved);

  const decision = ['submissionKnowledge', 'reasonCode'];
  shareReceiptFields(operationLookup, lookupDefinitions, 'ReceiptDecision', decision, lookupDefinitions.EconomyTaxReceipt);
  shareReceiptFields(operationLookup, lookupDefinitions, 'EarlierReceiptDecision', decision, lookupDefinitions.Receipt);
  shareReceiptFields(operationLookup, lookupDefinitions, 'BoundedReceiptDecision', decision, lookupDefinitions.BuildingBuildRecordReceipt);

  // Use one portable definition for all targets with exactly these index/version constraints.
  lookupDefinitions.EntityReference = lookupDefinitions.BuiltBuilding;
  const entityShape = JSON.stringify(lookupDefinitions.EntityReference);
  const entityNames = ['BuiltBuilding', 'ServiceBuilding', 'FareLine', 'TransportVehicleEntityRef',
    'LineServiceEntityRef', 'VehicleCountLine', 'LineToDelete', 'LineToColor', 'EconomyServiceReference', 'CityPolicyReference'];
  for (const name of entityNames) {
    if (JSON.stringify(lookupDefinitions[name]) !== entityShape)
      throw new Error('Mismatched operation lookup entity reference: ' + name);
    delete lookupDefinitions[name];
  }
  const entityRefs = new Set(entityNames.map(name => ref(name).$ref));
  function shareEntityReference(node) {
    if (!node || typeof node !== 'object') return;
    if (entityRefs.has(node.$ref)) node.$ref = ref('EntityReference').$ref;
    for (const child of Object.values(node)) shareEntityReference(child);
  }
  shareEntityReference(lookupDefinitions);
  operationLookup.$id = 'urn:skylineslink:contract:operation-lookup:43';
  operationLookup.description = '按提交键或操作 ID 查询模组和原生操作。';
  operationLookup.$defs.HistoryOrigin = operationLookup.$defs.HistoryOrigin.oneOf
    .find(branch => branch.properties.kind.const === 'mixed');
  delete operationLookup.$defs.Legacy;
  operationLookup.$defs.LiveLookup = shareClosedUnion(operationLookup.$defs.LiveLookup);
  const historicalOperation = operationLookup.properties.result.oneOf.find(branch => branch.properties.kind.const === 'history');
  historicalOperation.properties.lookup = shareClosedUnion(historicalOperation.properties.lookup);
  register({ name: 'operation-lookup-v43', schema: operationLookup });
  const taskCapture = schemas.get('native-task-capture');
  const capturedIdentity = Object.fromEntries([
    'environmentId', 'profileId', 'authorizationRecordRevision', 'authorityEpoch', 'grantEpoch', 'profileInstanceId',
  ].map(name => {
    const { description, ...field } = taskCapture.properties[name];
    return [name, field];
  }));
  register({ name: 'native-operation-capture', schema: {
    $schema: operationLookup.$schema,
    $id: 'urn:skylineslink:contract:native-operation-capture:12',
    description: '固定启动器从已发布历史读取一条原操作结果。',
    ...closedObject({
      formatVersion: { type: 'integer', minimum: 3, maximum: 3 },
      ...capturedIdentity,
      selector: operationLookup.properties.selector,
      source: historicalOperation.properties.source,
      lookup: historicalOperation.properties.lookup,
    }),
    $defs: operationLookup.$defs,
  } });

  // Toolbar discovery and re-resolution must agree, even for a stamp without a single road prefab.
  const placementPage = structuredClone(schemas.get('placement-assets-page-v2'));
  const placementResult = structuredClone(schemas.get('placement-asset-resolve-result'));
  placementPage.$id = 'urn:skylineslink:contract:placement-assets-page:4';
  placementResult.$id = 'urn:skylineslink:contract:placement-asset-resolve-result:3';
  const objectKinds = ['assetStamp', 'decal', 'object'];
  placementPage.$defs.Entry.properties.itemKind.enum.push(...objectKinds);
  placementResult.oneOf[0].properties.itemKind.enum.push(...objectKinds);
  register({ name: 'placement-assets-page-v4', schema: placementPage });
  register({ name: 'placement-asset-resolve-result-v3', schema: placementResult });
  registerReferenceRead(register, schemas.get('save-list-result-v4'));
  registerContentSearch(register, placementPage);
  registerModOperations(register, placementPage, schemas.get('city-policy-set-query-v2'));

  const options = structuredClone(schemas.get('transport-line-vehicle-options-result'));
  options.$id = 'urn:skylineslink:contract:transport-line-vehicle-options-result:2';
  options.description = '当前线路指定栏的原生车型选项及显式选择版本，供单栏配置复核。';
  const optionsPage = options.oneOf.find(branch => branch.properties.kind.const === 'transportVehicleOptions');
  optionsPage.properties.selectionVersion = { type: 'string', minLength: 64, maxLength: 64 };
  optionsPage.required.push('selectionVersion');
  register({ name: 'transport-line-vehicle-options-result-v2', schema: options });
  const optionsWithCapacity = structuredClone(options);
  optionsWithCapacity.$id = 'urn:skylineslink:contract:transport-line-vehicle-options-result:3';
  optionsWithCapacity.description = '当前栏的原生车型资格、单个预制件容量及显式选择版本。';
  const optionEntry = optionsWithCapacity.$defs.Entry;
  const capacity = { type: 'integer', minimum: 0, maximum: 2147483647 };
  optionEntry.properties.passengerCapacity = {
    ...nullable(capacity), description: '单个预制件的原生载客容量。未取得时为空。',
  };
  optionEntry.properties.cargoCapacity = {
    ...nullable(capacity), description: '单个预制件的原生货物容量。未取得时为空。',
  };
  optionEntry.required.push('passengerCapacity', 'cargoCapacity');
  register({ name: 'transport-line-vehicle-options-result-v3', schema: optionsWithCapacity });
  const lines = structuredClone(schemas.get('transport-line-list-result'));
  lines.$id = 'urn:skylineslink:contract:transport-line-list-result:2';
  lines.$defs.Line.properties.color = {
    ...nullable(lineColor),
    description: '原生线路颜色。四个通道各为 0 至 255。缺少原生颜色组件时为空。',
  };
  lines.$defs.Line.required.push('color');
  register({ name: 'transport-line-list-result-v2', schema: lines });
  const modesQuery = structuredClone(schemas.get('transport-line-modes-query'));
  modesQuery.$id = 'urn:skylineslink:contract:transport-line-modes-query:2';
  modesQuery.description = '查询当前加载的原生客货线路方式。从 modeOffset 0 开始，用 nextOffset 续读方式。可用 lineAssetOffset 续读同页方式的线路资产。';
  modesQuery.properties.lineAssetOffset = {
    ...modesQuery.properties.modeOffset, default: 0,
    description: '同一方式页中，每个方式的起始线路资产偏移。',
  };
  register({ name: 'transport-line-modes-query-v2', schema: modesQuery });
  const modes = structuredClone(schemas.get('transport-line-modes-result'));
  modes.$id = 'urn:skylineslink:contract:transport-line-modes-result:2';
  modes.description = '原生客货线路方式及解锁状态，附当前加载中可定位的线路资产引用。';
  modes.$defs.LineAsset = closedObject({
    index: { type: 'integer', minimum: 1, maximum: 2147483647 },
    version: { type: 'integer', minimum: 1, maximum: 2147483647 },
    nativeId: nullable({ type: 'string', minLength: 1, maxLength: 384 }),
    locked: { type: 'boolean' },
    snapDistance: { ...nullable({ type: 'number', minimum: 0, maximum: 1000000 }), description: '原生线路吸附距离，单位为米。' },
  });
  const modesPage = modes.oneOf.find(branch => branch.properties.kind.const === 'transportLineModes');
  modesPage.properties.lineAssetOffset = ref('Slot');
  modesPage.required.push('lineAssetOffset');
  modes.$defs.Mode.properties.lineAssetCount = nullable(ref('Slot'));
  modes.$defs.Mode.properties.lineAssets = {
    type: 'array', maxItems: 4, items: ref('LineAsset'),
    description: '从 lineAssetOffset 起的至多四项资产。偏移加本页数量小于 lineAssetCount 时，可继续读该方式的资产。',
  };
  modes.$defs.Mode.required.push('lineAssetCount', 'lineAssets');
  register({ name: 'transport-line-modes-result-v2', schema: modes });
  const waypoints = structuredClone(schemas.get('transport-line-waypoints-result'));
  waypoints.$id = 'urn:skylineslink:contract:transport-line-waypoints-result:2';
  waypoints.$defs.LanePosition = closedObject({
    lane: ref('Entity'), curvePosition: { type: 'number', minimum: 0, maximum: 1 },
  });
  const waypoint = waypoints.$defs.Waypoint;
  waypoint.properties.incomingLane = {
    ...nullable(ref('LanePosition')), description: '原生寻路使用的到达车道及曲线位置。',
  };
  waypoint.properties.outgoingLane = {
    ...nullable(ref('LanePosition')), description: '原生寻路使用的离开车道及曲线位置。',
  };
  waypoint.required.push('incomingLane', 'outgoingLane');
  register({ name: 'transport-line-waypoints-result-v2', schema: waypoints });
  // Keep the filename order used by existing generated sources.
  return [...schemas.keys()].map(name => name + '.json').sort().map(file => {
    const name = file.slice(0, -5);
    return { name, schema: schemas.get(name) };
  });
}
