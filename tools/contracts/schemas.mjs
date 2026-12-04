import { readdirSync, readFileSync } from 'node:fs';
import path from 'node:path';

const ref = name => ({ $ref: '#/$defs/' + name });
const nullable = schema => ({ anyOf: [schema, { type: 'null' }] });
const closedObject = properties => ({
  type: 'object', properties, required: Object.keys(properties), additionalProperties: false,
});

// These three immutable views expose the same durable mutation facts.
// Reuse the command and terminal journal definitions before compiling local refs.
function mutationHistory(schemas, journal, stem, previous, label, previousRecords) {
  const type = stem[0].toUpperCase() + stem.slice(1);
  const commandType = type + 'Command', receiptType = type + 'Receipt', recordType = type + 'Record';
  const records = stem + 'Records', capturedRecord = stem + 'Record';
  const terminal = journal.properties.entry.oneOf.find(entry => entry.properties.kind.const === stem + 'Terminal');
  const { kind, operationId, ...receipt } = terminal.properties;
  const definitions = {
    ServiceBuilding: journal.$defs.ServiceBuilding,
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
  function revision(family, previous, description) {
    const schema = structuredClone(schemas.get(family + '-v' + previous));
    schema.$id = 'urn:skylineslink:contract:' + family + ':' + (previous + 1);
    schema.description = description;
    Object.assign(schema.$defs, definitions);
    return { name: family + '-v' + (previous + 1), schema };
  }

  const checkpoint = revision('operation-history-checkpoint', previous.checkpoint, '保留原生' + label + '终态与既有已发布操作。');
  checkpoint.schema.properties[previousRecords].minItems = 0;
  checkpoint.schema.properties[records] = { type: 'array', items: record, minItems: 1, maxItems: 32 };
  checkpoint.schema.required.push(records);

  const capture = revision('native-operation-history-capture', previous.capture, '从当前授权和已发布检查点选择' + label + '终态。');
  capture.schema.properties.formatVersion.minimum++;
  capture.schema.properties.formatVersion.maximum++;
  capture.schema.properties[capturedRecord] = nullable(record);
  capture.schema.required.push(capturedRecord);

  const lookup = revision('operation-lookup', previous.lookup, '按提交键或操作 ID 查询' + label + '及既有操作。');
  const history = lookup.schema.properties.result.oneOf.find(branch => branch.properties.kind.const === 'history');
  history.properties.lookup.oneOf.push(closedObject({ kind: recordKind, record }));
  lookup.schema.$defs.LiveLookup.oneOf.push(closedObject({
    kind: recordKind, operationId: ref('Id'), originInstanceId: ref('Id'),
    state: ref('MutationState'), mayHaveApplied: { type: 'boolean' }, durability: ref('Durability'),
    target: ref(commandType), receipt: nullable(ref(receiptType)),
    sourceContext: ref('HistoryContext'),
  }));
  return [checkpoint, capture, lookup];
}

export function readContractSchemas(directory) {
  const schemas = new Map(readdirSync(directory).filter(file => file.endsWith('.json')).map(file =>
    [file.slice(0, -5), JSON.parse(readFileSync(path.join(directory, file), 'utf8'))]));
  const policyJournal = schemas.get('operation-journal-record-v29');
  const policyHistory = mutationHistory(schemas, policyJournal, 'buildingServicePolicy',
    { checkpoint: 21, capture: 20, lookup: 26 }, '设施政策', 'fixedUpgradeRecords');
  function register({ name, schema }) {
    if (schemas.has(name)) throw new Error('Duplicate contract source: ' + name);
    schemas.set(name, schema);
  }
  policyHistory.forEach(register);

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
  mutationHistory(schemas, districtJournal, 'buildingServiceDistrict',
    { checkpoint: 22, capture: 21, lookup: 27 }, '设施地区改配', 'buildingServicePolicyRecords').forEach(register);
  // Keep the filename order used by existing generated sources.
  return [...schemas.keys()].map(name => name + '.json').sort().map(file => {
    const name = file.slice(0, -5);
    return { name, schema: schemas.get(name) };
  });
}
