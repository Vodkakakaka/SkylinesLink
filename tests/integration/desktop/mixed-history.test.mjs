import test from 'node:test';
import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { createHash, randomBytes } from 'node:crypto';
import { readFile, writeFile, readdir } from 'node:fs/promises';
import { homedir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { currentMixedHistoryRevision, runHistoryProbe } from './history-probe.mjs';

const root = resolve(import.meta.dirname, '../../..');
const managedLauncher = join(root, 'artifacts/dotnet/bin/SkylinesLink.Launcher/debug/SkylinesLink.Launcher.exe');
const launcher = process.env.SKYLINESLINK_TEST_LAUNCHER ?? managedLauncher;
const runtime = join(root, 'artifacts/dotnet/bin/SkylinesLink.RuntimeProbe/debug/SkylinesLink.RuntimeProbe.exe');
const processProbe = join(root, 'artifacts/dotnet/bin/SkylinesLink.ProcessProbe/debug/SkylinesLink.ProcessProbe.exe');
const digest = bytes => createHash('sha256').update(bytes).digest();

function frame(document, revision = currentMixedHistoryRevision) {
  const body = Buffer.from(JSON.stringify(document));
  const head = Buffer.alloc(12); head.write('SLHC'); head.writeUInt16LE(revision, 4); head.writeUInt32LE(body.length, 8);
  const prefix = Buffer.concat([head, body]); return Buffer.concat([prefix, digest(prefix)]);
}

test('真实混合日志发布设置回执，Launcher 按原键和 ID 只读回读', { timeout: 40000 }, async () => {
  const environment = `probe-${randomBytes(12).toString('hex')}`;
  const directory = join(homedir(), '.skylineslink/environments', environment);
  const token = randomBytes(32).toString('hex');
  try {
    const fixture = await runHistoryProbe(runtime, ['--mixed-history-probe'], {
      environmentId: environment, profileId: 'Mixed.History.Reader', internalToken: token, includeSave: true, includeAutosave: true,
    }, { maximum: 4096, secret: token });
    assert.equal(fixture.code, 0);
    const ready = fixture.value;
    const history = join(directory, 'connection/operations.history');
    const raw = await readFile(history);
    assert.equal(raw.readUInt16LE(4), currentMixedHistoryRevision);
    const checkpoint = JSON.parse(raw.subarray(12, -32));
    assert.equal(checkpoint.saveRecords.length, 1);
    assert.equal(checkpoint.autosaveRecords.length, 2);
    const [verified, unknown] = checkpoint.autosaveRecords;
    const request = selector => ({ formatVersion: 3, environmentId: environment, profileId: ready.profileId,
      expectedAuthorityEpoch: ready.authorityEpoch, expectedGrantEpoch: ready.grantEpoch,
      expectedProfileInstanceId: ready.profileInstanceId, query: { kind: 'operation', selector } });
    const read = (selector) =>
      runHistoryProbe(launcher, ['--capture-history'], request(selector), { overlapped: true, secret: token });
    const key = { kind: 'submissionKey', submissionKey: verified.submissionKey };
    const id = { kind: 'operationId', operationId: verified.operationId };
    const [byKey, byId] = [await read(key), await read(id)];
    assert.equal(byKey.code, 0);
    assert.equal(byId.code, 0);
    assert.deepEqual(byKey.value, { ...byId.value, selector: key });
    for (const command of ['--read-history', '--read-history-v2', '--read-history-v3', '--read-operation-history']) {
      const retired = spawnSync(launcher, [command], { windowsHide: true, timeout: 5000 });
      assert.ifError(retired.error);
      assert.equal(retired.status, 1);
      assert.equal(retired.stdout.length, 0);
    }
    assert.equal(byKey.value.formatVersion, 3);
    assert.deepEqual(byKey.value.lookup, { kind: 'autosaveFound', record: verified });
    assert.deepEqual(verified.receipt.persisted, { enabled: true, intervalSeconds: 300, retentionCount: 0 });
    const interrupted = await read({ kind: 'submissionKey', submissionKey: unknown.submissionKey });
    assert.equal(interrupted.code, 0);
    assert.equal(interrupted.value.lookup.record.receipt.submissionKnowledge, 'unknown');
    assert.equal(interrupted.value.lookup.record.receipt.persisted, null);

    const oldLoad = { kind: 'submissionKey', submissionKey: ready.operationKey };
    const legacy = await read(oldLoad);
    assert.equal(legacy.code, 0);
    assert.equal(legacy.value.lookup.record.load.loadReturnValue, false);
    const saved = await read({ kind: 'operationId', operationId: checkpoint.saveRecords[0].operationId });
    assert.equal(saved.code, 0);
    assert.equal(saved.value.lookup.record.receipt.artifact.bytes, 4096);
    assert.equal(saved.value.lookup.record.receipt.reasonCode, 'SAVE_ARTIFACT_VERIFIED_WITHOUT_PREVIEW');
    assert.deepEqual(await readFile(history), raw);

    const malformed = Buffer.from(raw);
    const textOffset = malformed.indexOf(Buffer.from(JSON.stringify(verified.operationId)), 12);
    assert.ok(textOffset >= 12 && textOffset < malformed.length - 33);
    malformed[textOffset + 1] = 0xc0;
    digest(malformed.subarray(0, -32)).copy(malformed, malformed.length - 32);
    await writeFile(history, malformed);
    const rejectedUtf8 = await read(oldLoad);
    assert.equal(rejectedUtf8.code, 87);
    assert.equal(rejectedUtf8.bytes.length, 0);
    assert.deepEqual(await readFile(history), malformed);

    for (const change of [
      bad => { bad.autosaveRecords[0].submissionKey = ready.operationKey; },
      bad => { bad.autosaveRecords[0].receipt.applied = verified.target.expected; },
    ]) {
      const bad = structuredClone(checkpoint);
      change(bad);
      await writeFile(history, frame(bad));
      const rejected = await read(oldLoad);
      assert.equal(rejected.code, 87);
      assert.equal(rejected.bytes.length, 0);
    }
  } finally { cleanup(directory); }
});
test('Launcher 回查固定升级退款及同一检查点内的旧回执', { timeout: 40000 }, async () => {
  const environment = `probe-${randomBytes(12).toString('hex')}`;
  const directory = join(homedir(), '.skylineslink/environments', environment);
  const token = randomBytes(32).toString('hex');
  try {
    const fixture = await runHistoryProbe(runtime, ['--mixed-history-probe'], {
      environmentId: environment, profileId: 'Mixed.History.Reader', internalToken: token, includeFixedUpgradeRefund: true,
    }, { maximum: 4096, secret: token });
    assert.equal(fixture.code, 0);
    const ready = fixture.value;
    const historyPath = join(directory, 'connection/operations.history');
    const raw = await readFile(historyPath);
    assert.equal(raw.readUInt16LE(4), currentMixedHistoryRevision);
    const checkpoint = JSON.parse(raw.subarray(12, -32));
    const [legacy, refund] = checkpoint.fixedUpgradeRecords;
    assert.equal(legacy.receipt.charge, 230);
    assert.equal(refund.target.quote.cost, -100);
    assert.equal(refund.receipt.charge, -40);
    const read = (record) => runHistoryProbe(launcher, ['--capture-history'], {
      formatVersion: 3, environmentId: environment, profileId: ready.profileId,
      expectedAuthorityEpoch: ready.authorityEpoch, expectedGrantEpoch: ready.grantEpoch, expectedProfileInstanceId: ready.profileInstanceId,
      query: { kind: 'operation', selector: { kind: 'submissionKey', submissionKey: record.submissionKey } },
    }, { overlapped: true, secret: token });
    const receipt = await read(refund);
    assert.equal(receipt.code, 0);
    assert.equal(receipt.value.formatVersion, 3);
    assert.deepEqual(receipt.value.lookup, { kind: 'fixedUpgradeFound', record: refund });
    const compatible = await read(legacy);
    assert.equal(compatible.code, 0);
    assert.deepEqual(compatible.value.lookup, { kind: 'fixedUpgradeFound', record: legacy });

    const forged = structuredClone(checkpoint);
    forged.fixedUpgradeRecords[1].receipt.charge = -101;
    await writeFile(historyPath, frame(forged));
    const rejected = await read(legacy);
    assert.equal(rejected.code, 87);
    assert.equal(rejected.bytes.length, 0);
  } finally { cleanup(directory); }
});

async function fingerprint(directory) {
  const connection = join(directory, 'connection');
  const paths = ['activation.json', 'connection/authorization.json', 'connection/operations.history', 'connection/operations.journal'];
  const values = {};
  for (const path of paths) {
    const bytes = await readFile(join(directory, path));
    values[path] = { bytes: bytes.length, sha256: digest(bytes).toString('hex') };
  }
  values.connectionFiles = (await readdir(connection)).sort();
  return values;
}
function cleanup(directory) {
  execFileSync('pwsh', ['-NoProfile', '-NonInteractive', '-File', join(import.meta.dirname, 'remove-owned-probe.ps1'), '-ProbeRoot', directory],
    { windowsHide: true, stdio: 'pipe', timeout: 5000 });
}

test('Launcher 读回同一检查点的税率、线路时段、颜色、车型选择、零票价、设施政策和道路分区退款', { timeout: 40000 }, async () => {
  const environment = `probe-${randomBytes(12).toString('hex')}`;
  const directory = join(homedir(), '.skylineslink/environments', environment);
  const token = randomBytes(32).toString('hex');
  try {
    const fixture = await runHistoryProbe(runtime, ['--mixed-history-probe'], {
      environmentId: environment, profileId: 'Mixed.History.Reader', internalToken: token,
      includeLineDelete: true, includeLineColor: true, includeLineService: true, includeVehicleSelection: true, includeFare: true, includeServiceDistrict: true,
      includeServicePolicy: true, includeModAction: true, includeRoadZoningSettlement: true, includeEconomyTax: true,
    }, { maximum: 4096, secret: token });
    assert.equal(fixture.code, 0);
    const ready = fixture.value;
    const historyPath = join(directory, 'connection/operations.history');
    const raw = await readFile(historyPath);
    assert.equal(raw.readUInt16LE(4), currentMixedHistoryRevision);
    const checkpoint = JSON.parse(raw.subarray(12, -32));
    const [record] = checkpoint.roadZoningRecords;
    assert.equal(record.target.expectedNetAmount, -100);
    assert.equal(record.receipt.settledNetAmount, -40);
    assert.equal(record.receipt.submissionKnowledge, 'unknown');
    const request = selector => ({ formatVersion: 3, environmentId: environment, profileId: ready.profileId,
      expectedAuthorityEpoch: ready.authorityEpoch, expectedGrantEpoch: ready.grantEpoch,
      expectedProfileInstanceId: ready.profileInstanceId, query: { kind: 'operation', selector } });
    const read = (selector) =>
      runHistoryProbe(launcher, ['--capture-history'], request(selector), { overlapped: true, secret: token });
    const key = { kind: 'submissionKey', submissionKey: record.submissionKey };
    const id = { kind: 'operationId', operationId: record.operationId };
    const [deleted] = checkpoint.transportLineDeleteRecords;
    const deletedKey = { kind: 'submissionKey', submissionKey: deleted.submissionKey };
    assert.deepEqual(deleted.target, { line: { index: 88, version: 2 } });
    for (const selector of [deletedKey, { kind: 'operationId', operationId: deleted.operationId }]) {
      const receipt = await read(selector);
      assert.equal(receipt.code, 0);
      assert.deepEqual(receipt.value.selector, selector);
      assert.deepEqual(receipt.value.lookup, { kind: 'transportLineDeleteFound', record: deleted });
    }
    const [tax] = checkpoint.economyTaxRecords;
    const taxKey = { kind: 'submissionKey', submissionKey: tax.submissionKey };
    assert.deepEqual(tax.target, { area: 'commercial', educationLevel: null, resource: 'Food', expectedPercent: 10, desiredPercent: 14 });
    for (const selector of [taxKey, { kind: 'operationId', operationId: tax.operationId }]) {
      const result = await read(selector);
      assert.equal(result.code, 0);
      assert.deepEqual(result.value.lookup, { kind: 'economyTaxFound', record: tax });
    }
    const [feeAdjustment] = checkpoint.economyServiceFeeRecords;
    const feeAdjustmentKey = { kind: 'submissionKey', submissionKey: feeAdjustment.submissionKey };
    assert.equal(feeAdjustment.receipt.observed, Math.fround(0.1));
    const feeRead = await read(feeAdjustmentKey);
    assert.equal(feeRead.code, 0);
    assert.deepEqual(feeRead.value.lookup, { kind: 'economyServiceFeeFound', record: feeAdjustment });
    const [loanAdjustment] = checkpoint.economyLoanRecords;
    assert.deepEqual(loanAdjustment.target, { expectedPrincipal: 12000, desiredPrincipal: 0 });
    assert.equal(loanAdjustment.receipt.observed, 0);
    const loanRead = await read({ kind: 'operationId', operationId: loanAdjustment.operationId });
    assert.equal(loanRead.code, 0);
    assert.deepEqual(loanRead.value.lookup, { kind: 'economyLoanFound', record: loanAdjustment });
    const [budgetAdjustment] = checkpoint.economyServiceBudgetRecords;
    assert.deepEqual(budgetAdjustment.target, { servicePrefab: { index: 14, version: 2 }, expectedPercent: 100, desiredPercent: 125 });
    assert.equal(budgetAdjustment.receipt.observed, 125);
    const budgetRead = await read({ kind: 'submissionKey', submissionKey: budgetAdjustment.submissionKey });
    assert.equal(budgetRead.code, 0);
    assert.deepEqual(budgetRead.value.lookup, { kind: 'economyServiceBudgetFound', record: budgetAdjustment });
    const [policyAdjustment] = checkpoint.cityPolicyRecords;
    assert.deepEqual(policyAdjustment.target.replaces, { index: 66, version: 3 });
    assert.deepEqual(policyAdjustment.target.district, { index: 61, version: 3 });
    assert.deepEqual(policyAdjustment.receipt.observed, { active: true, adjustment: Math.fround(0.2) });
    for (const selector of [{ kind: 'submissionKey', submissionKey: policyAdjustment.submissionKey },
      { kind: 'operationId', operationId: policyAdjustment.operationId }]) {
      const result = await read(selector);
      assert.equal(result.code, 0);
      assert.deepEqual(result.value.lookup, { kind: 'cityPolicyFound', record: policyAdjustment });
    }

    const [painted] = checkpoint.transportLineColorRecords;
    const colorKey = { kind: 'submissionKey', submissionKey: painted.submissionKey };
    assert.deepEqual(painted.target.desired, { red: 255, green: 128, blue: 0, alpha: 255 });
    const color = await read(colorKey);
    assert.equal(color.code, 0);
    assert.deepEqual(color.value.lookup, { kind: 'transportLineColorFound', record: painted });
    assert.deepEqual(painted.receipt.observed, { color: painted.target.desired, registeredVehicles: 2, matchingVehicles: 2 });
    const [service] = checkpoint.transportLineServiceRecords;
    assert.deepEqual(service.target, { kind: 'schedule', line: { index: 71, version: 2 }, expected: 'day', desired: 'night' });
    assert.equal(service.receipt.observed, 'night');
    const serviceKey = { kind: 'submissionKey', submissionKey: service.submissionKey };
    for (const selector of [serviceKey, { kind: 'operationId', operationId: service.operationId }]) {
      const answer = await read(selector);
      assert.equal(answer.code, 0);
      assert.equal(answer.value.formatVersion, 3);
      assert.deepEqual(answer.value.selector, selector);
      assert.deepEqual(answer.value.lookup, { kind: 'transportLineServiceFound', record: service });
    }
    const [action] = checkpoint.modActionRecords;
    assert.equal(action.receipt.observed.result, 'partial');
    for (const selector of [{ kind: 'submissionKey', submissionKey: action.submissionKey },
      { kind: 'operationId', operationId: action.operationId }]) {
      const result = await read(selector);
      assert.equal(result.code, 0);
      assert.deepEqual(result.value.lookup, { kind: 'modActionFound', record: action });
    }
    const [selection] = checkpoint.transportVehicleSelectionRecords;
    assert.equal(selection.target.column, 'secondary');
    assert.deepEqual(selection.target.models, [{ index: 72, version: 3 }, { index: 75, version: 2 }]);
    const selectedBytes = Buffer.alloc(16);
    for (const [slot, { index, version }] of selection.target.models.entries()) {
      selectedBytes.writeInt32LE(index, slot * 8);
      selectedBytes.writeInt32LE(version, slot * 8 + 4);
    }
    assert.equal(selection.receipt.observed, digest(selectedBytes).toString('hex'));
    const selectionKey = { kind: 'submissionKey', submissionKey: selection.submissionKey };
    for (const selector of [selectionKey, { kind: 'operationId', operationId: selection.operationId }]) {
      const answer = await read(selector);
      assert.equal(answer.code, 0);
      assert.equal(answer.value.formatVersion, 3);
      assert.deepEqual(answer.value.selector, selector);
      assert.deepEqual(answer.value.lookup, { kind: 'transportVehicleSelectionFound', record: selection });
    }
    const [fare] = checkpoint.transportLineFareRecords;
    assert.deepEqual(fare.target, { line: { index: 71, version: 2 }, expectedAmount: 5, desiredAmount: 0 });
    assert.equal(fare.receipt.observed, 0);
    const fareKey = { kind: 'submissionKey', submissionKey: fare.submissionKey };
    for (const selector of [fareKey, { kind: 'operationId', operationId: fare.operationId }]) {
      const answer = await read(selector);
      assert.equal(answer.code, 0);
      assert.equal(answer.value.formatVersion, 3);
      assert.deepEqual(answer.value.selector, selector);
      assert.deepEqual(answer.value.lookup, { kind: 'transportLineFareFound', record: fare });
    }
    const [district] = checkpoint.buildingServiceDistrictRecords;
    assert.deepEqual(district.target, { building: { index: 44, version: 3 }, district: { index: 18, version: 2 },
      districtType: 'district', expected: true, desired: false });
    assert.equal(district.receipt.observed, false);
    for (const selector of [{ kind: 'submissionKey', submissionKey: district.submissionKey }, { kind: 'operationId', operationId: district.operationId }]) {
      const answer = await read(selector);
      assert.equal(answer.code, 0);
      assert.equal(answer.value.formatVersion, 3);
      assert.deepEqual(answer.value.selector, selector);
      assert.deepEqual(answer.value.lookup, { kind: 'buildingServiceDistrictFound', record: district });
    }
    const [policy] = checkpoint.buildingServicePolicyRecords;
    assert.deepEqual(policy.target, { building: { index: 44, version: 3 }, policy: 'emptying', expected: false, desired: true });
    for (const selector of [{ kind: 'submissionKey', submissionKey: policy.submissionKey }, { kind: 'operationId', operationId: policy.operationId }]) {
      const answer = await read(selector);
      assert.equal(answer.code, 0);
      assert.equal(answer.value.formatVersion, 3);
      assert.deepEqual(answer.value.selector, selector);
      assert.deepEqual(answer.value.lookup, { kind: 'buildingServicePolicyFound', record: policy });
    }
    for (const selector of [key, id]) {
      const result = await read(selector);
      assert.equal(result.code, 0);
      assert.equal(result.value.formatVersion, 3);
      assert.deepEqual(result.value.selector, selector);
      assert.deepEqual(result.value.lookup, { kind: 'roadZoningFound', record: record });
    }
    const oldLoad = { kind: 'submissionKey', submissionKey: ready.operationKey };
    const compatible = await read(oldLoad);
    assert.equal(compatible.code, 0);
    assert.equal(compatible.value.lookup.record.load.loadReturnValue, false);
    assert.deepEqual(await readFile(historyPath), raw);

    const invalidAction = structuredClone(checkpoint);
    invalidAction.modActionRecords[0].receipt.submissionKnowledge = 'notSubmitted';
    await writeFile(historyPath, frame(invalidAction));
    assert.equal((await read(fareKey)).code, 87);

    const forged = structuredClone(checkpoint);
    forged.transportVehicleSelectionRecords[0].receipt.observed = 'b'.repeat(64);
    await writeFile(historyPath, frame(forged));
    const rejected = await read(fareKey);
    assert.equal(rejected.code, 87);
    assert.equal(rejected.bytes.length, 0);

    const wrongSchedule = structuredClone(checkpoint);
    wrongSchedule.transportLineServiceRecords[0].receipt.observed = 'day';
    await writeFile(historyPath, frame(wrongSchedule));
    assert.equal((await read(serviceKey)).code, 87);

    const invalidDelete = structuredClone(checkpoint);
    invalidDelete.transportLineDeleteRecords[0].receipt.observed.otherLinksMissing = 1;
    await writeFile(historyPath, frame(invalidDelete));
    assert.equal((await read(deletedKey)).code, 87);

    const invalidFee = structuredClone(checkpoint);
    invalidFee.economyServiceFeeRecords[0].receipt.observed = 0.1;
    await writeFile(historyPath, frame(invalidFee));
    assert.equal((await read(feeAdjustmentKey)).code, 87, 'a non-native exact value is not a verified fee receipt');

    const invalidTax = structuredClone(checkpoint);
    invalidTax.economyTaxRecords[0].receipt.observed.commercialByResource[0] = 10;
    await writeFile(historyPath, frame(invalidTax));
    assert.equal((await read(deletedKey)).code, 87, 'an early matching record cannot hide invalid tax evidence');

    const invalidColor = structuredClone(checkpoint);
    invalidColor.transportLineColorRecords[0].receipt.observed.matchingVehicles = 1;
    await writeFile(historyPath, frame(invalidColor));
    assert.equal((await read(deletedKey)).code, 87, 'an early matching record cannot bypass a forged color result');

    const partialColor = structuredClone(checkpoint);
    partialColor.transportLineColorRecords[0].receipt = { submissionKnowledge: 'submitted',
      reasonCode: 'TRANSPORT_LINE_COLOR_UNCONFIRMED',
      observed: { color: painted.target.desired, registeredVehicles: null, matchingVehicles: null } };
    await writeFile(historyPath, frame(partialColor));
    const lineOnly = await read(colorKey);
    assert.equal(lineOnly.code, 0);
    assert.deepEqual(lineOnly.value.lookup, { kind: 'transportLineColorFound', record: partialColor.transportLineColorRecords[0] });

    await writeFile(historyPath, frame(checkpoint, 24));
    const previous = await read(fareKey);
    assert.equal(previous.code, 86);
    assert.equal(previous.bytes.length, 0);
  } finally { cleanup(directory); }
});

test('离线任务历史保留跨读档修订并校验来源', { timeout: 40000 }, async () => {
  const environment = `probe-${randomBytes(12).toString('hex')}`;
  const directory = join(homedir(), '.skylineslink/environments', environment);
  const token = randomBytes(32).toString('hex');
  try {
    const fixture = await runHistoryProbe(runtime, ['--mixed-history-probe'], {
      environmentId: environment, profileId: 'Mixed.History.Reader', internalToken: token, includeResume: true,
    }, { maximum: 4096, secret: token });
    assert.equal(fixture.code, 0);
    const ready = fixture.value;
    const history = join(directory, 'connection/operations.history');
    const raw = await readFile(history);
    assert.equal(raw.readUInt16LE(4), currentMixedHistoryRevision);
    const checkpoint = JSON.parse(raw.subarray(12, -32));
    const [proof] = checkpoint.taskResumeProofs;
    assert.equal(checkpoint.taskResumeProofs.length, 1);
    assert.equal(proof.source.operationId, checkpoint.saveRecords[0].operationId);

    const read = query => runHistoryProbe(launcher, ['--capture-history'], { formatVersion: 3, environmentId: environment,
      profileId: ready.profileId, expectedAuthorityEpoch: ready.authorityEpoch, expectedGrantEpoch: ready.grantEpoch,
      expectedProfileInstanceId: ready.profileInstanceId, query }, { overlapped: true, secret: token });
    const revised = await read({ kind: 'taskDecision', submissionKey: ready.reviseKey });
    assert.equal(revised.code, 0);
    assert.equal(revised.value.result.receipt.sequence, proof.sequence);
    assert.equal(revised.value.result.receipt.goalRevision, 2);
    assert.equal(revised.value.result.receipt.decision.source.instanceId, 'synthetic-new-source');
    const task = await read({ kind: 'task', taskId: ready.taskId });
    assert.equal(task.code, 0);
    assert.equal(task.value.result.summary.isStopped, true);
    const originalGoal = { kind: 'taskGoal', taskId: ready.taskId, goalRevision: 1, section: 'title', offset: 0, limit: 32 };
    const original = await read(originalGoal);
    assert.equal(original.code, 0);
    assert.equal(original.value.result.page.text, 'Fixture goal 1');
    assert.deepEqual(await readFile(history), raw);

    proof.source.version.sha256 = 'b'.repeat(64);
    await writeFile(history, frame(checkpoint));
    const rejected = await read(originalGoal);
    assert.equal(rejected.code, 87);
    assert.equal(rejected.bytes.length, 0);
  } finally { cleanup(directory); }
});

test('真实 CP2 发布和读取：完整Task/false、有限页、授权和坏尾全验证', { timeout: 60000 }, async () => {
  const environment = `probe-${randomBytes(12).toString('hex')}`;
  const directory = join(homedir(), '.skylineslink/environments', environment);
  const token = randomBytes(32).toString('hex');
  try {
    const fixture = await runHistoryProbe(runtime, ['--mixed-history-probe'], { environmentId: environment, profileId: 'Mixed.History.Reader', internalToken: token },
      { maximum: 4096, secret: token });
    assert.equal(fixture.code, 0);
    const ready = fixture.value;
    assert.equal(ready.kind, 'mixed-history-ready'); assert.equal(ready.environmentId, environment);
    assert.equal(ready.fixture, 'synthetic-known-facts-no-game');
    assert.equal(await readFile(join(directory, '.owned-probe'), 'utf8'), environment);
    const connection = join(directory, 'connection'), historyPath = join(connection, 'operations.history'), authPath = join(connection, 'authorization.json');
    const historyBytes = await readFile(historyPath), authBytes = await readFile(authPath);
    assert.equal(historyBytes.subarray(0, 4).toString('ascii'), 'SLHC'); assert.equal(historyBytes.readUInt16LE(4), currentMixedHistoryRevision);
    assert.deepEqual(digest(historyBytes.subarray(0, -32)), historyBytes.subarray(-32));
    const checkpoint = JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(historyBytes.subarray(12, -32)));
    assert.deepEqual(checkpoint.base.source, ready.source);
    assert.deepEqual(Object.keys(checkpoint), ['base'], 'known-empty record groups are omitted');
    assert.deepEqual(checkpoint.base.taskRecords.map(row => row.sequence), [2, 7, 8]);
    assert.equal(checkpoint.base.records[0].terminalSequence, 6);
    const baseline = await fingerprint(directory);
    const request = query => ({ formatVersion: 3, environmentId: environment, profileId: ready.profileId,
      expectedAuthorityEpoch: ready.authorityEpoch, expectedGrantEpoch: ready.grantEpoch,
      expectedProfileInstanceId: ready.profileInstanceId, query });
    const read = async (query, extra = {}) => {
      const result = await runHistoryProbe(launcher, ['--capture-history'], { ...request(query), ...extra }, { overlapped: true, secret: token });
      if (result.code === 0) {
        assert.equal(result.value.formatVersion, 1); assert.deepEqual(result.value.source, ready.source);
        assert.deepEqual(result.value.query, query); assert.equal(result.value.profileInstanceId, ready.profileInstanceId);
      } else assert.equal(result.bytes.length, 0, 'rejected selection must emit no partial DTO');
      return result;
    };
    const found = async query => { const result = await read(query); assert.equal(result.code, 0); return result.value.result; };
    const goalQuery = (revision, section, offset = 0, limit = 512) => ({ kind: 'taskGoal', taskId: ready.taskId, goalRevision: revision, section, offset, limit });
    const readOperation = query => runHistoryProbe(launcher, ['--capture-history'], request(query),
      { overlapped: true, maximum: 32768, secret: token });
    const selectedKey = { kind: 'submissionKey', submissionKey: ready.operationKey };
    const selectedId = { kind: 'operationId', operationId: ready.operationId };
    const byId = await readOperation({ kind: 'operation', selector: selectedId });
    const fromMixed = await readOperation({ kind: 'operation', selector: selectedKey });
    assert.equal(byId.code, 0); assert.equal(fromMixed.code, 0);
    assert.equal(fromMixed.value.formatVersion, 3); assert.equal(fromMixed.value.profileInstanceId, ready.profileInstanceId);
    assert.deepEqual(fromMixed.value.source, { kind: 'mixed', checkpoint: checkpoint.base.source });
    assert.deepEqual(fromMixed.value, { ...byId.value, selector: selectedKey });
    const noMatch = await readOperation({ kind: 'operation', selector: { kind: 'operationId', operationId: 'not-retained' } });
    assert.equal(noMatch.code, 0);
    assert.deepEqual(noMatch.value.lookup, { kind: 'unavailable', reason: 'HISTORY_NOT_COVERED' });
    assert.deepEqual(noMatch.value.source, fromMixed.value.source);
    const record = byId.value.lookup.record;
    assert.equal(byId.value.lookup.kind, 'found');
    assert.equal(record.state, 'failed'); assert.equal(record.load.loadReturnValue, false);
    assert.equal(record.mayHaveApplied, true); assert.equal(record.load.isObservationCurrent, false);
    assert.equal(record.sourceContext.gameState, 'ready'); assert.equal(record.sourceContext.cityId, null);
    assert.equal(record.load.observationContext.gameState, 'ready'); assert.equal(record.load.observationContext.cityId, null);
    assert.notEqual(record.originInstanceId, ready.source.producerInstanceId);
    const summary = await found({ kind: 'task', taskId: ready.taskId });
    assert.equal(summary.kind, 'task'); assert.equal(summary.summary.title, 'Fixture goal 2');
    assert.equal(summary.summary.goalRevision, 2); assert.equal(summary.summary.controlVersion, 2); assert.equal(summary.summary.isStopped, true);
    assert.equal(summary.summary.owner.profileInstanceId, ready.profileInstanceId);
    assert.equal(summary.summary.createdSequence, 2); assert.equal(summary.summary.lastDecisionSequence, 8);
    const created = await found({ kind: 'taskDecision', submissionKey: ready.createKey });
    const stopped = await found({ kind: 'taskDecision', submissionKey: ready.stopKey });
    assert.equal(created.receipt.decisionKind, 'create'); assert.equal(created.receipt.goalRevision, 1); assert.equal(created.receipt.controlVersion, 1);
    assert.equal(created.receipt.sequence, 2); assert.equal(stopped.receipt.decisionKind, 'stop');
    assert.equal(stopped.receipt.goalRevision, null); assert.equal(stopped.receipt.controlVersion, 2); assert.equal(stopped.receipt.sequence, 8);
    assert.equal(stopped.receipt.decision.source.gameState, 'ready'); assert.equal(stopped.receipt.decision.source.cityId, null);
    let text = '';
    for (const offset of [0, 512, 1024]) {
      const result = await found(goalQuery(1, 'requestText', offset));
      assert.equal(result.kind, 'taskGoal'); assert.equal(result.page.kind, 'text');
      assert.equal(result.page.text.isWellFormed(), true);
      assert.equal([...result.page.text].length, offset === 1024 ? 76 : 512);
      assert.equal(result.page.nextOffset, offset === 1024 ? null : offset + 512);
      text += result.page.text;
    }
    assert.equal(text, '😀'.repeat(1100), 'original revision remains available after later goal and Stop');
    const revised = await found(goalQuery(2, 'requestText'));
    assert.equal(revised.page.text, [...`第二版:${'🚆'.repeat(1096)}`].slice(0, 512).join(''));
    assert.equal(revised.page.text.isWellFormed(), true);
    const empty = await found(goalQuery(1, 'requestText', 1100));
    assert.equal(empty.page.text, ''); assert.equal(empty.page.nextOffset, null);
    assert.equal((await read(goalQuery(1, 'requestText', 1101))).code, 80);
    const list = await found(goalQuery(1, 'constraintsText', 0, 4));
    assert.deepEqual(list.page.items, Array.from({ length: 4 }, (_, i) => `${i}:${'😀'.repeat(254)}`));
    assert.equal(list.page.nextOffset, 4); assert.ok(list.page.items.every(item => [...item].length === 256 && item.isWellFormed()));
    const listEnd = await found(goalQuery(1, 'constraintsText', 4, 4));
    assert.equal(listEnd.page.items.length, 2); assert.equal(listEnd.page.nextOffset, null);
    assert.equal((await read(goalQuery(1, 'constraintsText', 0, 5))).code, 80);
    for (const query of [{ kind: 'task', taskId: 'not-covered' }, goalQuery(3, 'title'),
      { kind: 'taskDecision', submissionKey: { writeContextId: 'not-covered', requestId: 'one' } }]) {
      assert.deepEqual(await found(query), { kind: 'notCovered' });
    }
    const old = await read({ kind: 'task', taskId: ready.taskId }, { formatVersion: 2 });
    assert.equal(old.code, 80); assert.equal(old.bytes.length, 0);
    const summaryQuery = { kind: 'task', taskId: ready.taskId };
    const wrongIdentity = (ready.profileInstanceId[0] === 'a' ? 'b' : 'a') + ready.profileInstanceId.slice(1);
    assert.equal((await read(summaryQuery, { expectedProfileInstanceId: wrongIdentity })).code, 84);
    assert.equal((await read(summaryQuery, { expectedGrantEpoch: ready.grantEpoch + 1 })).code, 84);
    assert.deepEqual(await fingerprint(directory), baseline, 'all successful and rejected reads preserve authorization, activation, journal and checkpoint');
    for (const mutation of ['late-hash', 'late-cas']) {
      const bad = structuredClone(checkpoint), last = bad.base.taskRecords.at(-1).entry;
      if (mutation === 'late-hash') last.decision.commandHash = '0'.repeat(64);
      else last.controlVersion = 3; // Original hash/expectedControl remain valid; only the persisted CAS result is wrong.
      const corrupted = frame(bad); await writeFile(historyPath, corrupted);
      const before = await fingerprint(directory);
      assert.equal((await read(goalQuery(1, 'requestText', 0, 1))).code, 87, mutation);
      const operation = await readOperation({ kind: 'operation', selector: selectedKey });
      assert.equal(operation.code, 87); assert.equal(operation.bytes.length, 0,
        'selecting a matched operation still validates the entire mixed checkpoint');
      assert.deepEqual(await fingerprint(directory), before, 'a matching early one-scalar page never bypasses complete-file validation or repairs it');
    }
    await writeFile(historyPath, historyBytes);
    // A newly authorized reader may inspect old facts without becoming their
    // original owner. Reusing the profile name does not rewrite provenance.
    const replacement = JSON.parse(authBytes.toString('utf8'));
    replacement.recordRevision++;
    replacement.profiles[0].profileInstanceId = wrongIdentity;
    replacement.profiles[0].grantEpoch++;
    replacement.profiles[0].scopeMask = 1;
    await writeFile(authPath, JSON.stringify(replacement));
    const replacementBefore = await fingerprint(directory);
    assert.equal((await read(summaryQuery)).code, 84, 'the old incarnation remains invalid');
    const replacementRead = await runHistoryProbe(launcher, ['--capture-history'], {
      ...request(summaryQuery), expectedProfileInstanceId: wrongIdentity,
      expectedGrantEpoch: replacement.profiles[0].grantEpoch,
    }, { overlapped: true, secret: token });
    assert.equal(replacementRead.code, 0);
    assert.equal(replacementRead.value.profileInstanceId, wrongIdentity);
    assert.equal(replacementRead.value.grantEpoch, replacement.profiles[0].grantEpoch);
    assert.deepEqual(replacementRead.value.result.summary.owner, summary.summary.owner,
      'Read scope preserves the old owner and original decision epochs');
    assert.deepEqual(replacementRead.value.source, ready.source);
    assert.deepEqual(await fingerprint(directory), replacementBefore);
    await writeFile(authPath, authBytes);
    const revoked = JSON.parse(authBytes.toString('utf8'));
    revoked.recordRevision++; revoked.profiles[0].scopeMask = 0;
    await writeFile(authPath, JSON.stringify(revoked));
    const deniedBefore = await fingerprint(directory);
    assert.equal((await read(summaryQuery)).code, 83);
    assert.deepEqual(await fingerprint(directory), deniedBefore, 'unauthorized read does not repair or replace its private source');
    await writeFile(authPath, authBytes);
    assert.deepEqual(await fingerprint(directory), baseline, 'fixture-only mutations are restored before exact owned cleanup');
  } finally { cleanup(directory); }
});

test('读取真实发布且超过 1 MiB 的 CP2，仍只返回有限历史页', { timeout: 30000 }, async () => {
  const environment = `probe-${randomBytes(12).toString('hex')}`;
  const directory = join(homedir(), '.skylineslink/environments', environment);
  const token = randomBytes(32).toString('hex');
  try {
    const fixture = await runHistoryProbe(runtime, ['--mixed-history-probe'], { environmentId: environment, profileId: 'Large.History.Reader', internalToken: token, large: true },
      { maximum: 4096, secret: token });
    assert.equal(fixture.code, 0);
    const ready = fixture.value;
    assert.equal(ready.kind, 'mixed-history-ready'); assert.equal(ready.large, true);
    const checkpoint = await readFile(join(directory, 'connection/operations.history'));
    assert.ok(checkpoint.length > 1048576 && checkpoint.length <= 3 * ready.source.throughBytes + 262144 + 4096);
    assert.equal(checkpoint.readUInt16LE(4), currentMixedHistoryRevision); assert.deepEqual(digest(checkpoint.subarray(0, -32)), checkpoint.subarray(-32));
    assert.equal(ready.source.throughSequence, 23); assert.ok(ready.source.throughBytes > 1048576 && ready.source.throughBytes < 2097152);
    // This fixture is a fresh gen0 bank0 with no rotation. Count actual framed
    // bytes directly; do not re-encode its JSON or charge the fixed zero tail.
    const journal = await readFile(join(directory, 'connection/operations.journal'));
    const bodyStart = 4096 + 3 * 4096; let position = bodyStart;
    for (let sequence = 1; sequence <= ready.source.throughSequence; sequence++) {
      assert.equal(journal.subarray(position, position + 4).toString('ascii'), 'SLJO');
      const payloadLength = journal.readUInt32LE(position + 8), end = position + payloadLength + 44;
      assert.deepEqual(digest(journal.subarray(position, end - 32)), journal.subarray(end - 32, end));
      const row = JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(journal.subarray(position + 12, end - 32)));
      assert.equal(row.sequence, sequence); position = end;
    }
    assert.equal(position - bodyStart, ready.source.throughBytes, 'source B is exactly the original confirmed frame bytes, below fixed container EOF');
    assert.ok(position < journal.length);
    const before = await fingerprint(directory);
    const read = async query => {
      const result = await runHistoryProbe(launcher, ['--capture-history'], { formatVersion: 3, environmentId: environment, profileId: ready.profileId,
        expectedAuthorityEpoch: ready.authorityEpoch, expectedGrantEpoch: ready.grantEpoch,
        expectedProfileInstanceId: ready.profileInstanceId, query }, { overlapped: true, secret: token });
      assert.equal(result.code, 0); assert.deepEqual(result.value.source, ready.source); assert.deepEqual(result.value.query, query);
      assert.ok(result.bytes.length <= 32768); return result.value.result;
    };
    const summary = await read({ kind: 'task', taskId: ready.taskId });
    assert.equal(summary.summary.goalRevision, 17); assert.equal(summary.summary.controlVersion, 2); assert.equal(summary.summary.isStopped, true);
    assert.equal(summary.summary.title, '\u0085'.repeat(128));
    const goal = await read({ kind: 'taskGoal', taskId: ready.taskId, goalRevision: 1, section: 'requestText', offset: 0, limit: 512 });
    assert.equal(goal.page.text, '\u0085'.repeat(512)); assert.equal(goal.page.nextOffset, 512); assert.equal(goal.page.sequence, 2);
    const items = await read({ kind: 'taskGoal', taskId: ready.taskId, goalRevision: 1, section: 'constraintsText', offset: 0, limit: 4 });
    assert.deepEqual(items.page.items, Array(4).fill('\u0085'.repeat(256))); assert.equal(items.page.nextOffset, 4);
    const operation = await runHistoryProbe(launcher, ['--capture-history'], { formatVersion: 3, environmentId: environment,
      profileId: ready.profileId, expectedAuthorityEpoch: ready.authorityEpoch, expectedGrantEpoch: ready.grantEpoch,
      expectedProfileInstanceId: ready.profileInstanceId, query: { kind: 'operation', selector: { kind: 'operationId', operationId: ready.operationId } },
    }, { overlapped: true, secret: token });
    assert.equal(operation.code, 0);
    assert.equal(operation.value.lookup.record.load.loadReturnValue, false); assert.equal(operation.value.lookup.record.state, 'failed');
    assert.deepEqual(await fingerprint(directory), before, 'large complete-file reads leave every original private source and activation unchanged');
  } finally { cleanup(directory); }
});

test('CP2消费者沿用实际Deployment BCL依赖闭包，不Compile旁路规则副本', { timeout: 15000 }, async () => {
  const result = await runHistoryProbe(processProbe, ['task-rules', join(root, 'contracts/fixtures/task-rules-vectors.json')], '', { maximum: 8192 });
  assert.equal(result.code, 0); assert.equal(result.value.ruleAssembly, 'SkylinesLink.Deployment'); assert.equal(result.value.managed, true);
  const forbidden = name => /^(?:SkylinesLink\.(?:Application|Contracts|Infrastructure)|Newtonsoft\.Json)$/.test(name);
  assert.ok(!result.value.references.some(forbidden)); assert.ok(!result.value.consumerReferences.some(forbidden));
  // The managed manifest proves this managed boundary. Actual AOT references
  // are checked from ilc.rsp by write-nativeaot-notices.ps1 after publication.
  const dependencyLauncher = process.env.SKYLINESLINK_TEST_LAUNCHER_KIND === 'nativeaot' ? managedLauncher : launcher;
  const deps = JSON.parse(await readFile(join(dirname(dependencyLauncher), 'SkylinesLink.Launcher.deps.json'), 'utf8'));
  assert.ok(!Object.keys(deps.libraries).some(name => forbidden(name.split('/')[0])), 'actual managed Launcher dependency manifest stays BCL/Deployment only');
});

test('真实历史发布及查询完整0/8任务发现、原Stop身份与独立48KiB有限输出', { timeout: 60000 }, async () => {
  for (const taskCount of [0, 8]) {
    const environment = `probe-${randomBytes(12).toString('hex')}`;
    const directory = join(homedir(), '.skylineslink/environments', environment);
    const token = randomBytes(32).toString('hex');
    try {
      const fixture = await runHistoryProbe(runtime, ['--mixed-history-probe'], { environmentId: environment,
        profileId: 'Discovery.Reader.'.padEnd(64, 'a'), internalToken: token, taskCount }, { maximum: 4096, secret: token });
      assert.equal(fixture.code, 0);
      const ready = fixture.value;
      assert.equal(ready.taskCount, taskCount); assert.equal(ready.fixture, 'synthetic-known-facts-no-game');
      const connection = join(directory, 'connection');
      const historyPath = join(connection, 'operations.history'), authPath = join(connection, 'authorization.json');
      const historyBytes = await readFile(historyPath), authBytes = await readFile(authPath);
      const checkpoint = JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(historyBytes.subarray(12, -32)));
      const baseline = await fingerprint(directory);
      const request = query => ({ formatVersion: 3, environmentId: environment, profileId: ready.profileId,
        expectedAuthorityEpoch: ready.authorityEpoch, expectedGrantEpoch: ready.grantEpoch,
        expectedProfileInstanceId: ready.profileInstanceId, query });
      const read = async (query, extra = {}) => {
        const result = await runHistoryProbe(launcher, ['--capture-history'],
          { ...request(query), ...extra }, { maximum: 49152, overlapped: true, secret: token });
        if (result.code === 0) {
          assert.equal(result.value.formatVersion, 1); assert.deepEqual(result.value.query, query);
          assert.deepEqual(result.value.source, ready.source);
          assert.equal(result.value.environmentId, environment); assert.equal(result.value.profileId, ready.profileId);
          assert.equal(result.value.profileInstanceId, ready.profileInstanceId);
          assert.equal(result.value.authorityEpoch, ready.authorityEpoch); assert.equal(result.value.grantEpoch, ready.grantEpoch);
        } else assert.equal(result.bytes.length, 0, 'rejected complete-file selection emits no partial response');
        return result;
      };
      const found = async (query) => {
        const result = await read(query); assert.equal(result.code, 0); return result.value.result;
      };
      const listed = await read({ kind: 'tasks' }); assert.equal(listed.code, 0);
      assert.equal(listed.value.result.kind, 'tasks');
      const summaries = listed.value.result.tasks;
      const created = checkpoint.base.taskRecords.filter(row => row.entry.kind === 'taskCreated');
      const ids = created.map(row => row.entry.taskId).sort();
      assert.equal(summaries.length, taskCount); assert.deepEqual(summaries.map(value => value.taskId), ids);
      assert.deepEqual(Object.keys(listed.value.result).sort(), ['kind', 'tasks']);
      assert.equal((await read({ kind: 'tasks', hidden: true })).code, 80);
      assert.equal((await read({ kind: 'tasks' }, { expectedGrantEpoch: null })).code, 80);
      assert.equal((await read({ kind: 'tasks' }, { expectedGrantEpoch: ready.grantEpoch + 1 })).code, 84);
      assert.equal((await read({ kind: 'tasks' }, { expectedProfileInstanceId: '0'.repeat(32) })).code, 84);
      assert.equal((await read({ kind: 'tasks' }, { environmentId: environment.toUpperCase() })).code, 80);
      assert.equal((await read({ kind: 'tasks' }, { profileId: 'Other.Reader' })).code, 83);
      assert.deepEqual(await found({ kind: 'taskStopDecision', taskId: 'not-retained', expectedControlVersion: 1 }), { kind: 'notCovered' });
      assert.equal((await read({ kind: 'taskStopDecision', taskId: 'not-retained', expectedControlVersion: 0 })).code, 80);
      if (taskCount === 0) assert.deepEqual(summaries, []);
      else {
        assert.ok(listed.bytes.length > 32768, 'eight complete maximum-scalar summaries exceed the operation output limit');
        assert.ok(listed.bytes.length <= 49152, 'the actual generated writer fits the task output limit');
        assert.equal(ready.profileId.length, 64);
        assert.equal([...ready.source.producerVersion].length, 64); assert.equal([...ready.source.producerInstanceId].length, 128);
        assert.ok(summaries.every(value => [...value.taskId].length === 128 && [...value.cityId].length === 128 && [...value.title].length === 128));
        assert.equal(summaries.filter(value => value.isStopped).length, 4);
        assert.equal(summaries.filter(value => value.goalRevision === 2).length, 4);
        for (const summary of summaries) {
          const query = { kind: 'task', taskId: summary.taskId };
          assert.deepEqual(await found(query), { kind: 'task', summary });
          const selected = await found({ kind: 'taskStopDecision', taskId: summary.taskId, expectedControlVersion: 1 });
          const row = checkpoint.base.taskRecords.find(row => row.entry.kind === 'taskStopped' && row.entry.taskId === summary.taskId);
          if (!row) assert.deepEqual(selected, { kind: 'notCovered' }, 'confirmed unstopped history cannot prove current Stop absence');
          else {
            assert.equal(selected.kind, 'taskDecision');
            assert.deepEqual(selected.receipt, { taskId: row.entry.taskId, decisionKind: 'stop', goalRevision: null,
              controlVersion: row.entry.controlVersion, sequence: row.sequence, decision: row.entry.decision });
            assert.match(selected.receipt.decision.submissionKey.requestId, /^historical-stop-/);
            assert.equal(selected.receipt.decision.source.gameState, 'menu');
            assert.deepEqual(await found({ kind: 'taskDecision', submissionKey: row.entry.decision.submissionKey }), selected);
          }
          assert.deepEqual(await found({ kind: 'taskStopDecision', taskId: summary.taskId, expectedControlVersion: 2 }), { kind: 'notCovered' });
        }
        // A create hash covers source/goal, not the assigned task identity. This
        // legal fixture-only identity change distinguishes Ordinal from scalar
        // or culture sorting without changing the writer's maximum-byte sample.
        const ordinal = structuredClone(checkpoint);
        const unstopped = ordinal.base.taskRecords.find(row => row.entry.kind === 'taskCreated' &&
          !ordinal.base.taskRecords.some(other => other.entry.taskId === row.entry.taskId && other.entry.kind !== 'taskCreated'));
        const oldId = unstopped.entry.taskId; unstopped.entry.taskId = '\ue000'.repeat(128);
        await writeFile(historyPath, frame(ordinal));
        const ordered = await found({ kind: 'tasks' });
        assert.deepEqual(ordered.tasks.map(value => value.taskId), ids.filter(id => id !== oldId).concat(unstopped.entry.taskId).sort());
        assert.equal(ordered.tasks.at(-1).taskId, unstopped.entry.taskId, 'Ordinal compares UTF-16 code units');
        await writeFile(historyPath, historyBytes);
        const earlyStop = checkpoint.base.taskRecords.find(row => row.entry.kind === 'taskStopped').entry;
        for (const mutation of ['late-hash', 'late-cas']) {
          const bad = structuredClone(checkpoint), last = bad.base.taskRecords.at(-1).entry;
          if (mutation === 'late-hash') last.decision.commandHash = '0'.repeat(64); else last.controlVersion++;
          await writeFile(historyPath, frame(bad));
          const damaged = await fingerprint(directory);
          assert.equal((await read({ kind: 'tasks' })).code, 87);
          assert.equal((await read({ kind: 'taskStopDecision', taskId: earlyStop.taskId, expectedControlVersion: 1 })).code, 87);
          assert.deepEqual(await fingerprint(directory), damaged, 'neither selection repairs a bad tail or emits an early match');
        }
        await writeFile(historyPath, historyBytes);
      }
      assert.deepEqual(await fingerprint(directory), baseline, 'all successful and rejected reads preserve original private files');
      const revoked = JSON.parse(authBytes.toString('utf8'));
      revoked.recordRevision++; revoked.profiles[0].scopeMask = 0;
      await writeFile(authPath, JSON.stringify(revoked));
      const denied = await fingerprint(directory);
      assert.equal((await read({ kind: 'tasks' })).code, 83);
      assert.equal((await read({ kind: 'taskStopDecision', taskId: ids[0] ?? 'not-retained', expectedControlVersion: 1 })).code, 83);
      assert.deepEqual(await fingerprint(directory), denied);
      await writeFile(authPath, authBytes);
      const replacement = JSON.parse(authBytes.toString('utf8'));
      replacement.recordRevision++; replacement.profiles[0].grantEpoch++;
      const newInstance = (ready.profileInstanceId[0] === 'a' ? 'b' : 'a') + ready.profileInstanceId.slice(1);
      replacement.profiles[0].profileInstanceId = newInstance;
      await writeFile(authPath, JSON.stringify(replacement));
      assert.equal((await read({ kind: 'tasks' })).code, 84, 'same profile name cannot erase the fixed reader incarnation');
      const newRead = await runHistoryProbe(launcher, ['--capture-history'], { ...request({ kind: 'tasks' }),
        expectedGrantEpoch: replacement.profiles[0].grantEpoch, expectedProfileInstanceId: newInstance },
        { maximum: 49152, overlapped: true, secret: token });
      assert.equal(newRead.code, 0); assert.equal(newRead.value.profileInstanceId, newInstance);
      assert.equal(newRead.value.grantEpoch, replacement.profiles[0].grantEpoch);
      assert.deepEqual(newRead.value.result, listed.value.result, 'a new Read subject preserves historical owners and does not acquire their Control');
      await writeFile(authPath, authBytes);
      assert.deepEqual(await fingerprint(directory), baseline);
    } finally { cleanup(directory); }
  }
});
