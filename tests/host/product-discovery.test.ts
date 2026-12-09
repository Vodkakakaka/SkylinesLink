import { test } from 'node:test';
import assert from 'node:assert/strict';
import { resolve } from 'node:path';
import { randomBytes } from 'node:crypto';
import { setTimeout as delay } from 'node:timers/promises';
import { Client, StreamableHTTPClientTransport } from '@modelcontextprotocol/client';
import { startRelayChild, relayClientTransport } from './relay-fixture.ts';
import { startRuntimeFixture } from './runtime-fixture.ts';
import { capabilities, requireContract, schemaIds, type OperationLookupV41, type SystemResourcesResultV2, type TaskCreateDecisionLookup, type TaskCreateResult,
  type TaskWriteContext, type TaskListV2, type TaskGoalReviseQuery, type TaskGoalRevisionDecision } from '../../contracts/ts/index.ts';
import { startHttpHost, type HttpHost } from '../../src/host/src/mcp/transports/http.ts';
import { DiscoveredGameClient } from '../../src/host/src/game-client/discovered-game-client.ts';
import { NativeHistoryReader } from '../../src/host/src/game-client/history-reader.ts';

test('真实SDK→产品Host→net48：双Host按原键查持久受理、发行拒绝、即时撤权', { timeout: 15000 }, async () => {
  const fixture = await startRuntimeFixture({ operationProbe: true });
  const clients: Client[] = []; const relays: Awaited<ReturnType<typeof startRelayChild>>[] = [];
  let withhold: { requestId: string; wait: AbortController } | undefined;
  const connect = async (modern: boolean, coreHash = fixture.coreManifestSha256) => {
    const args = ['--transport', 'stdio', '--profile', 'probe', '--environment', 'PROBE', '--core-manifest-sha256', coreHash];
    assert.equal(args.join(' ').includes(fixture.token), false);
    const relay = await startRelayChild(resolve('../../artifacts/host/host.cjs'), args, { env: { ...process.env, USERPROFILE: fixture.base } });
    relays.push(relay);
    const transport = relayClientTransport(relay, message => {
      const pending = withhold;
      if (modern || !pending || !('result' in message)) return true;
      const decision = message.result.structuredContent as TaskGoalRevisionDecision | undefined;
      if (decision?.submissionKey?.requestId !== pending.requestId) return true;
      withhold = undefined;
      queueMicrotask(() => pending.wait.abort());
      return false;
    });
    const client = new Client({ name: 'isolated-product-test', version: '1' }, { capabilities: {}, versionNegotiation: { mode: modern ? { pin: '2026-07-28' } : 'legacy' } });
    clients.push(client); await client.connect(transport);
    assert.equal(client.getNegotiatedProtocolVersion(), modern ? '2026-07-28' : '2025-11-25');
    return client;
  };
  try {
    const legacy = await connect(false); const modern = await connect(true);
    for (const client of [legacy, modern]) assert.deepEqual((await client.listTools()).tools.map(tool => tool.name).sort(), capabilities.map(capability => capability.toolName).sort());
    assert.equal((await fixture.command('metrics')).authenticated, 0, 'initialize/list must not connect to the game');
    for (const client of [legacy, modern]) {
      const result = await client.callTool({ name: 'skylines_context', arguments: {} });
      assert.equal(result.isError, undefined); assert.equal((result.structuredContent as { instanceId: string }).instanceId, fixture.ready.instanceId);
      assert.equal(JSON.stringify(result).includes(fixture.token), false);
      const lookup = await client.callTool({ name: 'skylines_operation_get', arguments: { selector: { kind: 'operationId', operationId: 'missing' } } });
      assert.notEqual(lookup.isError, true);
      assert.deepEqual(lookup.structuredContent, { selector: { kind: 'operationId', operationId: 'missing' },
        result: { kind: 'live', instanceId: fixture.ready.instanceId, lookup: { kind: 'absent' } } });
      const tasks = await client.callTool({ name: 'skylines_tasks_list', arguments: {} });
      assert.notEqual(tasks.isError, true);
      assert.deepEqual(tasks.structuredContent, { instanceId: fixture.ready.instanceId, tasks: [] });
    }
    assert.equal((await fixture.command('metrics')).authenticated, 2);
    // 仅私有探针 stdin 受理固定合成 Load 意图并抑制回执，不调用原生，也不增加产品提交工具。
    const writeContext = await fixture.command({ command: 'context' });
    assert.equal(writeContext.kind, 'write-context');
    assert.equal(typeof writeContext.writeContextId, 'string');
    const key = { writeContextId: writeContext.writeContextId as string, requestId: 'ack-suppressed-request' };
    assert.deepEqual(await fixture.command({ command: 'submit-lost-ack', ...key }), { kind: 'ack-suppressed' });
    let operationId: string | undefined;
    for (const client of [legacy, modern]) {
      const result = await client.callTool({ name: 'skylines_operation_get', arguments: { selector: { kind: 'submissionKey', submissionKey: key } } });
      assert.notEqual(result.isError, true);
      requireContract(schemaIds.OperationLookupV41, result.structuredContent);
      const envelope = result.structuredContent as OperationLookupV41;
      assert.deepEqual(envelope.selector, { kind: 'submissionKey', submissionKey: key });
      assert.equal(envelope.result.kind, 'live');
      if (envelope.result.kind !== 'live') throw new Error('Expected current authority result.');
      assert.equal(envelope.result.instanceId, fixture.ready.instanceId);
      const lookup = envelope.result.lookup;
      assert.equal(lookup.kind, 'found');
      if (lookup.kind !== 'found') throw new Error('Expected confirmed operation in the real journal.');
      assert.equal(lookup.state, 'queued'); assert.equal(lookup.mayHaveApplied, false); assert.equal(lookup.durability, 'durable');
      assert.equal(lookup.originInstanceId, fixture.ready.instanceId);
      if (operationId !== undefined) assert.equal(lookup.operationId, operationId); else operationId = lookup.operationId;
      assert.deepEqual(JSON.parse((result.content[0] as { text: string }).text), result.structuredContent);
      const byId = await client.callTool({ name: 'skylines_operation_get', arguments: { selector: { kind: 'operationId', operationId: lookup.operationId } } });
      assert.deepEqual(byId.structuredContent, { selector: { kind: 'operationId', operationId: lookup.operationId }, result: envelope.result });
    }
    const duplicate = await fixture.command({ command: 'submit', ...key });
    assert.equal(duplicate.kind, 'accepted'); assert.equal(duplicate.operationId, operationId);

    const loaded = await fixture.command('load-generation');
    const scope = { instanceId: String(fixture.ready.instanceId), generation: String(loaded.generation) };
    const stale = await legacy.callTool({ name: 'skylines_task_context_issue', arguments: { ...scope, instanceId: 'previous-instance' } });
    assert.equal((stale.structuredContent as { error: { code: string } }).error.code, 'STALE_CONTEXT');
    const issued = await legacy.callTool({ name: 'skylines_task_context_issue', arguments: scope });
    assert.notEqual(issued.isError, true);
    const issuedValue = issued.structuredContent as TaskWriteContext;
    requireContract(schemaIds.TaskWriteContext, issuedValue);
    assert.deepEqual(issuedValue, { ...scope, writeContextId: issuedValue.writeContextId });
    const submissionKey = { writeContextId: issuedValue.writeContextId, requestId: 'task-before-ack' };
    const scalar = '\u0001';
    const maximumItems = Array.from({ length: 16 }, () => scalar.repeat(256));
    const goal = { kind: 'statedIntent', title: scalar.repeat(128), requestText: scalar.repeat(2048),
      constraintsText: maximumItems, acceptanceText: maximumItems };
    assert.ok(Buffer.byteLength(JSON.stringify({ submissionKey, goal })) > 62000);
    const created = await legacy.callTool({ name: 'skylines_task_create', arguments: { submissionKey, goal } });
    assert.notEqual(created.isError, true);
    const createdValue = created.structuredContent as TaskCreateResult;
    requireContract(schemaIds.TaskCreateResult, createdValue);
    assert.deepEqual(createdValue.submissionKey, submissionKey);
    assert.ok(createdValue.lookup.kind === 'found' || createdValue.lookup.kind === 'pending');
    const taskId = createdValue.lookup.taskId;
    const queried = async () => modern.callTool({ name: 'skylines_task_create_get', arguments: { submissionKey } });
    let recovered = await queried();
    for (let i = 0; i < 25 && (recovered.structuredContent as TaskCreateDecisionLookup)?.result?.lookup?.kind === 'pending'; i++) {
      await new Promise(resolve => setTimeout(resolve, 10));
      recovered = await queried();
    }
    assert.notEqual(recovered.isError, true);
    const recoveredValue = recovered.structuredContent as TaskCreateDecisionLookup;
    requireContract(schemaIds.TaskCreateDecisionLookup, recoveredValue);
    assert.equal(recoveredValue.result.kind, 'live');
    assert.equal(recoveredValue.result.instanceId, scope.instanceId);
    assert.equal(recoveredValue.result.lookup.kind, 'found');
    assert.deepEqual(recoveredValue.submissionKey, submissionKey);
    assert.equal(recoveredValue.result.lookup.taskId, taskId);
    const taskList = await modern.callTool({ name: 'skylines_tasks_list', arguments: {} });
    const listing = taskList.structuredContent as TaskListV2;
    requireContract(schemaIds.TaskListV2, listing);
    assert.deepEqual(listing.tasks.find(task => task.taskId === taskId)?.origin, { ...scope, cityId: null });
    const retry = await modern.callTool({ name: 'skylines_task_create', arguments: { submissionKey, goal } });
    assert.deepEqual(retry.structuredContent, { submissionKey, lookup: recoveredValue.result.lookup });
    const conflict = await modern.callTool({ name: 'skylines_task_create', arguments: { submissionKey, goal: { ...goal, title: 'Different intent' } } });
    assert.equal((conflict.structuredContent as { error: { code: string } }).error.code, 'IDEMPOTENCY_CONFLICT');
    assert.deepEqual((conflict.structuredContent as { error: { selector: unknown } }).error.selector, { kind: 'submissionKey', submissionKey });

    const revise = (client: Client, args: TaskGoalReviseQuery, signal?: AbortSignal) => client.callTool({
      name: 'skylines_task_goal_revise', arguments: args,
    }, { timeout: 4000, ...(signal ? { signal } : {}) });
    const revision = (requestId: string, title: string, expectedGoalRevision = 1): TaskGoalReviseQuery => ({
      taskId, submissionKey: { ...submissionKey, requestId }, expectedGoalRevision, expectedControlVersion: 1,
      goal: { kind: 'statedIntent', title, requestText: title, acceptanceText: [], constraintsText: [] },
    });
    const readRevision = async (key: typeof submissionKey, client = modern) => {
      const query = () => client.callTool({ name: 'skylines_task_goal_revise_get', arguments: { submissionKey: key } });
      let observed = await query();
      for (let i = 0; i < 25 && (observed.structuredContent as TaskGoalRevisionDecision)?.result?.lookup.kind === 'pending'; i++) {
        await new Promise(resolve => setTimeout(resolve, 10)); observed = await query();
      }
      assert.notEqual(observed.isError, true);
      const value = observed.structuredContent as TaskGoalRevisionDecision;
      requireContract(schemaIds.TaskGoalRevisionDecision, value);
      assert.deepEqual(value.submissionKey, key); assert.equal(value.result.kind, 'live');
      assert.equal(value.result.instanceId, scope.instanceId); assert.equal(value.result.lookup.kind, 'found');
      return { decision: value, receipt: value.result.lookup.receipt };
    };
    const applicants = [revision('revision-contender-a', 'Contender A'), revision('revision-contender-b', 'Contender B')];
    const competing = await Promise.all([revise(legacy, applicants[0]!), revise(modern, applicants[1]!)]);
    const winner = competing.findIndex(result => result.isError !== true);
    assert.ok(winner >= 0);
    const loser = competing[1 - winner]!;
    assert.equal(loser.isError, true);
    assert.ok(['BUSY', 'TASK_VERSION_CONFLICT'].includes((loser.structuredContent as { error: { code: string } }).error.code));
    const winnerArgs = applicants[winner]!;
    const firstRevision = await readRevision(winnerArgs.submissionKey, winner === 0 ? modern : legacy);
    assert.equal(firstRevision.receipt.goalRevision, 2);
    assert.equal(firstRevision.receipt.controlVersion, 1);
    const losingKey = applicants[1 - winner]!.submissionKey;
    const losingRead = await modern.callTool({ name: 'skylines_task_goal_revise_get', arguments: { submissionKey: losingKey } });
    assert.deepEqual(losingRead.structuredContent, { submissionKey: losingKey,
      result: { kind: 'live', instanceId: scope.instanceId, lookup: { kind: 'absent' } } });
    const rejected = await modern.callTool({ name: 'skylines_task_goal_revise_get', arguments: { submissionKey } });
    assert.equal((rejected.structuredContent as { error: { code: string } }).error.code, 'COMMAND_KIND_MISMATCH');

    const lost = revision('revision-with-lost-response', 'Recovered revision', 2);
    const waiting = new AbortController();
    withhold = { requestId: lost.submissionKey.requestId, wait: waiting };
    await assert.rejects(revise(legacy, lost, waiting.signal));
    assert.equal(withhold, undefined, 'a real revision result was received by the relay and withheld from the SDK');
    const recoveredRevision = await readRevision(lost.submissionKey);
    assert.equal(recoveredRevision.receipt.goalRevision, 3);
    assert.deepEqual((await revise(modern, lost)).structuredContent, recoveredRevision.decision);
    const changedRetry = await revise(modern, { ...lost, goal: { ...lost.goal, title: 'Changed retry' } });
    assert.equal((changedRetry.structuredContent as { error: { code: string } }).error.code, 'IDEMPOTENCY_CONFLICT');
    assert.deepEqual((changedRetry.structuredContent as { error: { selector: unknown } }).error.selector,
      { kind: 'submissionKey', submissionKey: lost.submissionKey });
    const staleControl = await revise(modern, { ...revision('stale-control-revision', 'Stale control', 3), expectedControlVersion: 2 });
    assert.equal((staleControl.structuredContent as { error: { code: string } }).error.code, 'TASK_VERSION_CONFLICT');
    const nextLoad = await fixture.command('load-generation');
    const fresh = await modern.callTool({ name: 'skylines_task_context_issue', arguments: { ...scope, generation: String(nextLoad.generation) } });
    const staleScope = await revise(modern, { ...revision('different-load-revision', 'Wrong load', 3),
      submissionKey: { writeContextId: (fresh.structuredContent as TaskWriteContext).writeContextId, requestId: 'different-load-revision' } });
    assert.equal((staleScope.structuredContent as { error: { code: string } }).error.code, 'STALE_CONTEXT');
    assert.deepEqual((await revise(modern, lost)).structuredContent, recoveredRevision.decision);

    const mismatch = await connect(false, 'b'.repeat(64));
    const mismatchResult = await mismatch.callTool({ name: 'skylines_context', arguments: {} });
    assert.equal((mismatchResult.structuredContent as { error: { code: string } }).error.code, 'INCOMPATIBLE_COMPONENT');
    assert.equal((await fixture.command('metrics')).authenticated, 2, 'mismatched release must not connect');
    assert.equal((await fixture.command('revoke')).kind, 'revoked');
    for (const client of [legacy, modern]) {
      const result = await client.callTool({ name: 'skylines_context', arguments: {} });
      assert.equal(result.isError, true); assert.equal((result.structuredContent as { error: { code: string } }).error.code, 'UNAUTHORIZED');
      const guide = await client.callTool({ name: 'skylines_guidance_get', arguments: { guideId: 'getting-started' } });
      assert.notEqual(guide.isError, true); assert.equal((guide.structuredContent as { sourceKind: string }).sourceKind, 'productGuide');
      const stillDenied = await client.callTool({ name: 'skylines_context', arguments: {} });
      assert.equal(stillDenied.isError, true);
      // The rejection can close the existing pipe before this later read; neither
      // classification permits public guide access to reopen the game session.
      assert.ok(['UNAUTHORIZED', 'GAME_UNAVAILABLE'].includes((stillDenied.structuredContent as { error: { code: string } }).error.code));
    }
  } finally {
    const results = await Promise.allSettled(clients.map(client => client.close()));
    await Promise.all(relays.map(relay => relay.cleanup())); await fixture.stop();
    for (const result of results) if (result.status === 'rejected') throw result.reason;
  }
});

test('真实HTTP两跳：两代SDK经发现与net48查回同一持久受理，发行/撤权拒绝且实际清理', { timeout: 15000 }, async () => {
  const fixture = await startRuntimeFixture({ operationProbe: true });
  const clients: Client[] = [];
  const hosts: HttpHost[] = [];
  // 外部凭据只属于隔离夹具；runtime的持久externalHttpToken仍为null。
  // 随机端口只验证两跳，固定生产端口和 profile 配置由发布入口验收。
  const bearer = randomBytes(32).toString('hex');
  assert.equal(bearer === fixture.token, false, 'HTTP and internal credentials must be independent');
  const connect = async (modern: boolean, coreHash = fixture.coreManifestSha256, scopes = ['read']) => {
    const game = new DiscoveredGameClient({ userProfile: fixture.base, environment: 'probe', profile: 'probe', coreManifestSha256: coreHash });
    const host = await startHttpHost({ game, port: 0, authorization: { token: bearer, profileId: 'isolated-http-profile', scopes } });
    hosts.push(host);
    // 即使是有效的内部token，也不能直接越过HTTP这一跳。
    const denied = await fetch(host.url, { method: 'POST', headers: { authorization: `Bearer ${fixture.token}`, 'content-type': 'application/json' }, body: '{}' });
    assert.equal(denied.status, 401); await denied.arrayBuffer();
    const client = new Client({ name: 'isolated-http-discovery-test', version: '1' }, { capabilities: {}, versionNegotiation: { mode: modern ? { pin: '2026-07-28' } : 'legacy' } });
    clients.push(client);
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${bearer}` } } }));
    assert.equal(client.getNegotiatedProtocolVersion(), modern ? '2026-07-28' : '2025-11-25');
    assert.deepEqual((await client.listTools()).tools.map(tool => tool.name).sort(), capabilities.map(capability => capability.toolName).sort());
    return client;
  };
  const noSecrets = (value: unknown) => {
    const json = JSON.stringify(value);
    assert.equal(json.includes(fixture.token) || json.includes(bearer), false, 'MCP output must not disclose either credential');
  };
  try {
    const legacy = await connect(false), modern = await connect(true);
    const lazy = await fixture.command('metrics');
    assert.equal(lazy.authenticated, 0, 'HTTP initialize/list must not authenticate an internal pipe');
    assert.equal(lazy.connected, 0, 'HTTP initialize/list must not open an internal pipe');
    for (const client of [legacy, modern]) {
      const blocked = await client.callTool({ name: 'skylines_task_context_issue',
        arguments: { instanceId: String(fixture.ready.instanceId), generation: '1' } });
      assert.equal((blocked.structuredContent as { error: { code: string } }).error.code, 'UNAUTHORIZED');
      const deniedStop = await client.callTool({ name: 'skylines_task_stop',
        arguments: { taskId: 'uncovered-task', expectedControlVersion: 1 } });
      assert.equal((deniedStop.structuredContent as { error: { code: string } }).error.code, 'UNAUTHORIZED');
      const submissionKey = { writeContextId: 'fixture', requestId: 'read-only' };
      for (const [name, args] of [
        ['skylines_save_create', { name: 'New local save', maximumBytes: 4096 }],
        ['skylines_save_reopen', { metadataAssetId: 'a'.repeat(32), fingerprint: null }],
        ['skylines_continue_game', { metadataAssetId: 'a'.repeat(32), candidateVersion: 'b'.repeat(64) }],
        ['skylines_game_exit', { saveOperationId: null }],
        ['skylines_new_game_start', { metadataAssetId: 'a'.repeat(32), dataAssetId: 'b'.repeat(32),
          configuration: { cityName: null, themeId: null, modeId: 'Normal', leftHandTraffic: false, naturalDisasters: true } }],
        ['skylines_simulation_speed_set', { speed: 0 }],
        ['skylines_land_purchase', { scope: { instanceId: String(fixture.ready.instanceId), generation: '1' },
          selectionFingerprint: 'e'.repeat(64), tileCount: 2, expectedCost: 1200, expectedUpkeepChange: -13 }],
        ['skylines_development_node_unlock', { scope: { instanceId: String(fixture.ready.instanceId), generation: '1' },
          entityIndex: 39, entityVersion: 7, expectedPointCost: 3 }],
      ] as const) {
        const denied = await client.callTool({ name, arguments: { submissionKey, ...args } });
        const { error } = denied.structuredContent as { error: { code: string; selector: unknown } };
        assert.equal(error.code, 'UNAUTHORIZED');
        assert.deepEqual(error.selector, { kind: 'submissionKey', submissionKey });
      }
    }
    assert.equal((await fixture.command('metrics')).authenticated, 0, 'read-only HTTP cannot forward write admission to the internal Control profile');

    const context = await fixture.command({ command: 'context' });
    assert.equal(context.kind, 'write-context'); assert.equal(typeof context.writeContextId, 'string');
    const key = { writeContextId: context.writeContextId as string, requestId: 'http-ack-suppressed-request' };
    assert.deepEqual(await fixture.command({ command: 'submit-lost-ack', ...key }), { kind: 'ack-suppressed' });
    let operationId: string | undefined;
    for (const client of [legacy, modern]) {
      const result = await client.callTool({ name: 'skylines_operation_get', arguments: { selector: { kind: 'submissionKey', submissionKey: key } } });
      assert.notEqual(result.isError, true); noSecrets(result);
      requireContract(schemaIds.OperationLookupV41, result.structuredContent);
      const resources = await client.callTool({ name: 'skylines_system_resources_get', arguments: {} });
      assert.notEqual(resources.isError, true);
      noSecrets(resources);
      requireContract(schemaIds.SystemResourcesResultV2, resources.structuredContent);
      const sample = resources.structuredContent as SystemResourcesResultV2;
      assert.equal(sample.instanceId, fixture.ready.instanceId);
      assert.ok(sample.systemLogicalProcessors !== null && sample.systemLogicalProcessors > 0);
      assert.ok(sample.processWorkingSetBytes !== null && sample.processWorkingSetBytes > 0);
      const envelope = result.structuredContent as OperationLookupV41;
      assert.deepEqual(envelope.selector, { kind: 'submissionKey', submissionKey: key });
      assert.equal(envelope.result.kind, 'live');
      if (envelope.result.kind !== 'live') throw new Error('Expected current authority result.');
      assert.equal(envelope.result.instanceId, fixture.ready.instanceId);
      const lookup = envelope.result.lookup;
      assert.equal(lookup.kind, 'found');
      if (lookup.kind !== 'found') throw new Error('Expected the accepted record from the real journal.');
      assert.equal(lookup.state, 'queued'); assert.equal(lookup.mayHaveApplied, false); assert.equal(lookup.durability, 'durable');
      assert.equal(lookup.originInstanceId, fixture.ready.instanceId);
      if (operationId === undefined) operationId = lookup.operationId; else assert.equal(lookup.operationId, operationId);
      assert.deepEqual(JSON.parse((result.content[0] as { text: string }).text), result.structuredContent);
      const byId = await client.callTool({ name: 'skylines_operation_get', arguments: { selector: { kind: 'operationId', operationId: lookup.operationId } } });
      assert.deepEqual(byId.structuredContent, { selector: { kind: 'operationId', operationId: lookup.operationId }, result: envelope.result }); noSecrets(byId);
      const observed = await client.callTool({ name: 'skylines_context', arguments: {} });
      assert.notEqual(observed.isError, true);
      assert.equal((observed.structuredContent as { instanceId: string }).instanceId, fixture.ready.instanceId); noSecrets(observed);
    }
    assert.equal((await fixture.command('metrics')).authenticated, 2);
    const repeated = await fixture.command({ command: 'submit', ...key });
    assert.equal(repeated.kind, 'accepted'); assert.equal(repeated.operationId, operationId);

    const mismatch = await connect(false, 'b'.repeat(64));
    const rejected = await mismatch.callTool({ name: 'skylines_context', arguments: {} });
    assert.equal(rejected.isError, true);
    assert.equal((rejected.structuredContent as { error: { code: string } }).error.code, 'INCOMPATIBLE_COMPONENT'); noSecrets(rejected);
    assert.equal((await fixture.command('metrics')).authenticated, 2, 'release mismatch must fail before internal authentication');

    const controller = await connect(true, fixture.coreManifestSha256, ['control']);
    const loaded = await fixture.command('load-known-city');
    const issued = await controller.callTool({ name: 'skylines_task_context_issue',
      arguments: { instanceId: String(fixture.ready.instanceId), generation: String(loaded.generation) } });
    assert.notEqual(issued.isError, true);
    const submissionKey = { writeContextId: (issued.structuredContent as TaskWriteContext).writeContextId, requestId: 'http-task-key' };
    const created = await controller.callTool({ name: 'skylines_task_create', arguments: { submissionKey,
      goal: { kind: 'statedIntent', title: 'HTTP goal', requestText: 'Record the goal only.', constraintsText: [], acceptanceText: [] } } });
    assert.notEqual(created.isError, true); noSecrets(created);
    const byKey = await controller.callTool({ name: 'skylines_task_create_get', arguments: { submissionKey } });
    assert.equal((byKey.structuredContent as { error: { code: string } }).error.code, 'UNAUTHORIZED');
    const queryCreation = () => modern.callTool({ name: 'skylines_task_create_get', arguments: { submissionKey } });
    let reader = await queryCreation();
    for (let i = 0; i < 25 && (reader.structuredContent as TaskCreateDecisionLookup)?.result?.lookup.kind === 'pending'; i++) {
      await new Promise(resolve => setTimeout(resolve, 10)); reader = await queryCreation();
    }
    assert.notEqual(reader.isError, true);
    const readback = reader.structuredContent as TaskCreateDecisionLookup;
    requireContract(schemaIds.TaskCreateDecisionLookup, readback);
    assert.deepEqual(readback.submissionKey, submissionKey);
    assert.equal(readback.result.kind, 'live');
    assert.equal(readback.result.lookup.kind, 'found');
    const goalArgs = { selector: { taskId: 'uncovered-task', goalRevision: 1, section: 'title', offset: 0, limit: 16 } };
    const deniedGoal = await controller.callTool({ name: 'skylines_task_goal_get', arguments: goalArgs });
    assert.equal((deniedGoal.structuredContent as { error: { code: string } }).error.code, 'UNAUTHORIZED');
    const readGoal = await modern.callTool({ name: 'skylines_task_goal_get', arguments: goalArgs });
    assert.notEqual(readGoal.isError, true);
    requireContract(schemaIds.TaskGoalLookup, readGoal.structuredContent);

    const revisionKey = { ...submissionKey, requestId: 'http-revision' };
    const reviseArgs: TaskGoalReviseQuery = { taskId: readback.result.lookup.taskId, submissionKey: revisionKey,
      expectedGoalRevision: 1, expectedControlVersion: 1,
      goal: { kind: 'statedIntent', title: 'HTTP revision', requestText: 'Keep the same task.', constraintsText: [], acceptanceText: [] } };
    const deniedRevision = await modern.callTool({ name: 'skylines_task_goal_revise', arguments: reviseArgs });
    assert.equal((deniedRevision.structuredContent as { error: { code: string } }).error.code, 'UNAUTHORIZED');
    const revised = await controller.callTool({ name: 'skylines_task_goal_revise', arguments: reviseArgs });
    assert.notEqual(revised.isError, true); noSecrets(revised);
    const deniedLookup = await controller.callTool({ name: 'skylines_task_goal_revise_get', arguments: { submissionKey: revisionKey } });
    assert.equal((deniedLookup.structuredContent as { error: { code: string } }).error.code, 'UNAUTHORIZED');
    const allowedLookup = await modern.callTool({ name: 'skylines_task_goal_revise_get', arguments: { submissionKey: revisionKey } });
    assert.notEqual(allowedLookup.isError, true); noSecrets(allowedLookup);
    const lookup = allowedLookup.structuredContent as TaskGoalRevisionDecision;
    requireContract(schemaIds.TaskGoalRevisionDecision, lookup);
    assert.equal(lookup.result.kind, 'live');
    assert.ok(lookup.result.lookup.kind === 'pending' || lookup.result.lookup.kind === 'found');
    assert.equal(lookup.result.lookup.receipt.goalRevision, 2);

    assert.equal((await fixture.command('revoke')).kind, 'revoked');
    for (const client of [legacy, modern]) {
      // 外Bearer仍有效；此拒绝来自真实runtime的实时授权，不是HTTP模拟拒绝。
      const result = await client.callTool({ name: 'skylines_operation_get', arguments: { selector: { kind: 'submissionKey', submissionKey: key } } });
      assert.equal(result.isError, true);
      assert.equal((result.structuredContent as { error: { code: string } }).error.code, 'UNAUTHORIZED'); noSecrets(result);
    }
  } finally {
    const clientsClosed = await Promise.allSettled(clients.map(client => client.close()));
    try {
      const hostsClosed = await Promise.allSettled(hosts.map(host => host.close()));
      for (const host of hosts) {
        assert.equal(host.server.listening, false);
        assert.deepEqual(host.usage(), { requests: 0, pipelines: 0, connections: 0, handlers: 0 });
      }
      for (const result of [...clientsClosed, ...hostsClosed]) if (result.status === 'rejected') throw result.reason;
    } finally {
      // stop等待真实net48退出，并检查连接和owned payload的数量/容量都归零。
      await fixture.stop();
    }
  }
});

for (const reason of ['quitting', 'stop'] as const) {
  test(`真实HTTP退出收尾 ${reason}`, { timeout: 25000 }, async () => {
    const normal = reason === 'quitting';
    const fixture = await startRuntimeFixture({ operationProbe: normal, nativeHistory: normal });
    const reader = normal ? new NativeHistoryReader(resolve('../../artifacts/dotnet/bin/SkylinesLink.Launcher/debug/SkylinesLink.Launcher.exe')) : undefined;
    const game = new DiscoveredGameClient({ userProfile: fixture.base, environment: fixture.environment, profile: 'probe',
      coreManifestSha256: fixture.coreManifestSha256 }, reader ? { historyReader: reader } : {});
    const bearer = randomBytes(32).toString('hex');
    const client = new Client({ name: 'http-quit-fixture', version: '1' }, { capabilities: {} });
    let host: HttpHost | undefined;
    try {
      host = await startHttpHost({ game, port: 0, authorization: { token: bearer, profileId: 'probe', scopes: ['read', 'control'] } });
      await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${bearer}` } } }));
      const online = await client.callTool({ name: 'skylines_context', arguments: {} });
      assert.equal((online.structuredContent as { instanceId: string }).instanceId, fixture.ready.instanceId);
      assert.equal((await fixture.command('metrics')).authenticated, 1);
      const context = normal ? await fixture.command({ command: 'context' }) : undefined;
      const submissionKey = { writeContextId: String(context?.writeContextId), requestId: 'http-quit-published-operation' };
      const finished = normal ? await fixture.command({ command: 'submit-complete-false', ...submissionKey }) : undefined;
      const started = performance.now();
      await fixture.finish(reason);
      assert.equal(await fixture.exit, 0);
      if (normal) {
        assert.equal(host.server.listening, true);
        const selector = { kind: 'submissionKey', submissionKey };
        const query = async (source: 'live' | 'history') => client.callTool({ name: 'skylines_operation_get', arguments: { selector, source } });
        const live = await query('live');
        assert.deepEqual((live.structuredContent as { error: { code: string; selector: unknown } }).error.selector, selector);
        assert.equal((live.structuredContent as { error: { code: string } }).error.code, 'HOST_DRAINING');
        const receipt = await client.callTool({ name: 'skylines_game_launch_get', arguments: { requestId: 'b'.repeat(32) } });
        assert.equal((receipt.structuredContent as { error: { code: string } }).error.code, 'LAUNCH_LOOKUP_UNAVAILABLE');
        const write = await client.callTool({ name: 'skylines_game_exit', arguments: { submissionKey, saveOperationId: null } });
        const error = (write.structuredContent as { error: { code: string; mayHaveApplied: boolean; selector: unknown } }).error;
        assert.equal(error.code, 'HOST_DRAINING');
        assert.equal(error.mayHaveApplied, false);
        assert.deepEqual(error.selector, selector);
        const read = async () => {
          const history = await query('history');
          assert.notEqual(history.isError, true, JSON.stringify(history.structuredContent));
          requireContract(schemaIds.OperationLookupV41, history.structuredContent);
          const lookup = history.structuredContent as OperationLookupV41;
          assert.deepEqual(lookup.selector, selector);
          assert.equal(lookup.result.kind, 'history');
          if (lookup.result.kind !== 'history') throw new Error('Expected published history.');
          assert.equal(lookup.result.access, 'offlineLease');
          assert.equal(lookup.result.lookup.kind, 'found');
          if (lookup.result.lookup.kind !== 'found') throw new Error('Expected the same original operation.');
          assert.equal(lookup.result.lookup.record.operationId, finished?.operationId);
          assert.equal(lookup.result.lookup.record.originInstanceId, fixture.ready.instanceId);
        };
        await read();
        await delay(Math.max(0, started + 12_000 - performance.now()));
        await read();
      }
      await host.closed;
      const elapsed = performance.now() - started;
      if (normal) assert.ok(elapsed >= 14_500 && elapsed < 17_000, `HTTP drain deadline drifted or extended: ${elapsed}ms`);
      else assert.ok(elapsed < 5000, `Unannounced disconnect started a drain window: ${elapsed}ms`);
      assert.equal(host.server.listening, false);
      assert.deepEqual(host.usage(), { requests: 0, pipelines: 0, connections: 0, handlers: 0 });
      assert.ok(!reader || reader.usage.readers === 0);
      await assert.rejects(fetch(host.url));
    } finally {
      try { await client.close(); }
      finally { try { await (host ? host.close() : game.close()); } finally { await fixture.stop(); } }
    }
  });
}
