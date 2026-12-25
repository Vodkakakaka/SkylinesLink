import { test } from 'node:test';
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';
import { randomBytes } from 'node:crypto';
import { setTimeout as delay } from 'node:timers/promises';
import { Client, StreamableHTTPClientTransport } from '@modelcontextprotocol/client';
import { StdioClientTransport } from '@modelcontextprotocol/client/stdio';
import { InMemoryTransport, type CallToolResult } from '@modelcontextprotocol/server';
import { capabilities, schemaIds, requireContract } from '../../contracts/ts/index.ts';
import { startHttpHost } from '../../src/host/src/mcp/transports/http.ts';
import { createMcpServer } from '../../src/host/src/mcp/server.ts';
import { createToolHandlers, WorkBudget } from '../../src/host/src/tool-handlers.ts';
import { runCli } from '../../src/host/src/composition/cli.ts';
import { GameClientError } from '../../src/host/src/game-client/game-client.ts';
import { guideTranslations } from '../../src/host/src/guidance/content.ts';
import { LocalReads } from '../../src/host/src/guidance/local-reads.ts';
import { measureJson } from '../../src/host/src/shared/json-budget.ts';
import { probeLimits } from '../../src/host/src/shared/limits.ts';
import { maximumToolPageBytes } from '../../src/host/src/mcp/tool-pages.ts';
import { productVersion } from '../../src/host/src/shared/identity.ts';
import type { GuidanceSearchResult, LandStateV2, LandQuery } from '../../contracts/ts/index.ts';
import { requireProgression } from '../../src/host/src/game-client/progression-result.ts';
import { bindGameRead } from '../../src/host/src/game-client/game-read.ts';
import { requireLandState } from '../../src/host/src/game-client/land-result.ts';
import { requireDevelopmentNodePage } from '../../src/host/src/game-client/development-node-result.ts';

const localNames = ['skylines_capability_describe', 'skylines_capability_search', 'skylines_guidance_get', 'skylines_guidance_search'];

test('建造目录的资产来源页在两份 MCP 投影内保留完整字段', () => {
  const ref = { index: 2147483647, version: -2147483648 };
  const scope = { instanceId: '\u0001'.repeat(128), generation: '9223372036854775807' };
  const entry = { ref, itemKind: 'building', name: '\u0001'.repeat(128),
    nativeId: 'BuildingPrefab/' + '%01'.repeat(165) + 'ab', locked: false,
    lotCells: { width: 2147483647, depth: 2147483647 }, baseObjectCost: 4294967295, defaultNetworkCost: 4294967295,
    content: { source: 'paradoxMods', prerequisites: ['content', 'mod'].map(kind => ({
      kind, ref, dlcId: -2147483648, modId: '\u0001'.repeat(64), requiresAccount: false, available: false,
    })) } };
  const page = { kind: 'page', scope, group: ref, offset: 2147483600, totalSlots: 2147483647,
    entries: Array.from({ length: 11 }, () => entry), next: { offset: 2147483611, membership: 'a'.repeat(64) } };
  requireContract(schemaIds.PlacementAssetsPageV4, page);
  measureJson({ jsonrpc: '2.0', id: '\u0001'.repeat(128), result: { structuredContent: page,
    content: [{ type: 'text', text: JSON.stringify(page) }] } }, probeLimits);
});

test('分区读取的 64 格、有界名称和双投影同时满足响应上限', () => {
  const rows = Array.from({ length: 64 }, (_, i) => ({
    block: { index: 2147483500 + i, version: 2147483647 }, column: 9, row: 5,
    x: -999999.123456789, z: -999999.123456789, directionX: -0.12345678912345678, directionZ: -0.8765432112345678,
    zoneType: 65472 + i, visible: false, occupied: false, blocked: false, overridden: false, updating: false,
  }));
  const zoneTypes = rows.map(({ zoneType }, i) => ({ id: zoneType, name: i < 4 ? '\u0001'.repeat(128) : null,
    nameReason: i < 4 ? null : 'NAME_BUDGET' }));
  const result = { kind: 'cells', scope: { instanceId: '\u0001'.repeat(128), generation: '9223372036854775807' },
    bounds: { minX: -1000000, minZ: -1000000, maxX: -999744, maxZ: -999744 }, simulationFrame: 4294967295,
    cellSize: 8, partialReason: 'WORK_LIMIT', zoneTypes, cells: rows };
  requireContract(schemaIds.ZoneCellsResult, result);
  measureJson({ jsonrpc: '2.0', id: '\u0001'.repeat(128), result: { structuredContent: result,
    content: [{ type: 'text', text: JSON.stringify(result) }] } }, probeLimits);
});

test('分区类型目录的最大页和双投影在普通响应额度内', () => {
  const result = { kind: 'types', scope: { instanceId: '\u0001'.repeat(128), generation: '9223372036854775807' },
    afterId: 65518, nextAfterId: 65534, complete: true, entries: Array.from({ length: 16 }, (_, i) => ({
      id: 65519 + i, prefab: { index: 2147483600 + i, version: 2147483647 }, name: '\u0001'.repeat(128),
      category: 'residential', locked: false,
    })) };
  requireContract(schemaIds.ZoneTypesResult, result);
  measureJson({ jsonrpc: '2.0', id: '\u0001'.repeat(128), result: { structuredContent: result,
    content: [{ type: 'text', text: JSON.stringify(result) }] } }, probeLimits);
});

test('64 个原生地块的几何和双投影在普通响应额度内', () => {
  const lot = { column: -6, row: 11, widthCells: 22, depthCells: 12, zoneType: 65535, ceilingY: -32768,
    cornerLeft: false, cornerRight: false,
    corners: Array.from({ length: 4 }, () => ({ x: -999999.123456789, z: -999999.123456789 })) };
  const result = { kind: 'lots', scope: { instanceId: '\u0001'.repeat(128), generation: '9223372036854775807' }, simulationFrame: 4294967295,
    blocks: Array.from({ length: 8 }, (_, i) => ({ block: { index: 2147483600 + i, version: 2147483647 },
      observation: { kind: 'observed', roadEdge: { index: 2147483647, version: 2147483647 }, partialReason: 'LOT_LIMIT',
        lots: Array.from({ length: 8 }, () => lot) } })) };
  requireContract(schemaIds.ZoneLotsResult, result);
  measureJson({ jsonrpc: '2.0', id: '\u0001'.repeat(128), result: { structuredContent: result,
    content: [{ type: 'text', text: JSON.stringify(result) }] } }, probeLimits);
});

test('完整分区预检的 64 格和候选版本在普通回包额度内', () => {
  const result = { kind: 'assessment', scope: { instanceId: '\u0001'.repeat(128), generation: '9223372036854775807' },
    target: { id: 65535, prefab: { index: 2147483647, version: 2147483647 } },
    simulationFrame: 4294967295, overwrite: false, partialReason: null, candidateVersion: 'f'.repeat(64),
    cells: Array.from({ length: 64 }, (_, i) => ({
      block: { index: 2147483500 + i, version: 2147483647 }, column: 9, row: 5,
      x: -999999.123456789, z: -999999.123456789, directionX: -0.12345678912345678, directionZ: -0.8765432112345678,
      before: i === 0 ? null : 65534, decision: i === 0 ? 'changeCandidate' : 'preserveExisting',
    })),
  };
  requireContract(schemaIds.ZonePaintPreflightV2, result);
  measureJson({ jsonrpc: '2.0', id: '\u0001'.repeat(128), result: { structuredContent: result,
    content: [{ type: 'text', text: JSON.stringify(result) }] } }, probeLimits);
});

test('发展树分页保持观察代次和游标，资格与实际点数一致', () => {
  const scope = { instanceId: 'development-fixture', generation: '2' };
  const query = { scope, afterEntityIndex: 22, limit: 1 };
  const entry = { entityIndex: 29, entityVersion: 3, prefabName: 'Node', pointCost: 4, availability: 'eligible',
    service: null, prerequisiteAlternatives: [{ entityIndex: 7, entityVersion: 2 }] };
  const page = { kind: 'page', scope, availablePoints: 4, entries: [entry], nextAfterEntityIndex: 29 };
  assert.deepEqual(requireDevelopmentNodePage(query, page), page);
  assert.throws(() => requireDevelopmentNodePage(query, { ...page, availablePoints: 3 }), { code: 'INVALID_GAME_RESULT' });
  assert.throws(() => requireDevelopmentNodePage(query, { ...page, nextAfterEntityIndex: 30 }), { code: 'INVALID_GAME_RESULT' });
  assert.throws(() => requireDevelopmentNodePage(query, { ...page, scope: { ...scope, generation: '3' } }), { code: 'INVALID_GAME_RESULT' });
});

test('发展树最大页面的重复 MCP 文本和 JSON 回包仍在普通额度内', () => {
  const definition = capabilities.find(row => row.id === 'progression.development.list')!;
  const limit = (definition.inputSchema.properties as { limit: { maximum: number } }).limit.maximum;
  const scope = { instanceId: '\u0000'.repeat(128), generation: '9223372036854775807' };
  const id = (index: number) => ({ entityIndex: 2147483600 + index, entityVersion: -2147483648 });
  const entries = Array.from({ length: limit }, (_, index) => ({ ...id(index), prefabName: '\u0000'.repeat(128), pointCost: 2147483647,
    availability: 'prerequisitesLocked', service: id(0), prerequisiteAlternatives: Array.from({ length: 16 }, (_, index) => id(index)) }));
  const page = requireDevelopmentNodePage({ scope, afterEntityIndex: null, limit }, {
    kind: 'page', scope, entries, availablePoints: 2147483647, nextAfterEntityIndex: entries.at(-1)!.entityIndex,
  });
  measureJson({ jsonrpc: '2.0', id: '\u0000'.repeat(128), result: { structuredContent: page,
    content: [{ type: 'text', text: JSON.stringify(page) }] } }, probeLimits);
});

test('购地报价拒绝重复实体、错误结算资格及其他存档加载代次', async () => {
  const scope = { instanceId: 'land-fixture', generation: '3' };
  const query: LandQuery = { kind: 'quote', scope };
  const tile = { entityIndex: 29, entityVersion: 3 };
  const quote: LandStateV2 = { kind: 'quote', scope, selection: [tile], remainingPermits: 1, cash: 0, cost: 0,
    upkeepChange: -15, restrictions: [], selectionFingerprint: 'a'.repeat(64) };
  requireContract(schemaIds.LandStateV2, quote);
  requireLandState(query, quote);
  assert.throws(() => requireLandState(query, { ...quote, selection: [tile, tile] }), { code: 'INVALID_GAME_RESULT' });
  assert.throws(() => requireLandState(query, { ...quote, restrictions: ['UNLIMITED_MONEY', 'UNLIMITED_MONEY'] }), { code: 'INVALID_GAME_RESULT' });
  assert.throws(() => requireLandState(query, { ...quote, remainingPermits: 0 }), { code: 'INVALID_GAME_RESULT' });
  const read = bindGameRead(capabilities.find(item => item.id === 'progression.land.get')!)!;
  await assert.rejects(read({ call: async () => ({ ...quote, scope: { ...scope, generation: '4' } }) },
    query, new AbortController().signal), { code: 'INVALID_GAME_RESULT' });
  requireLandState(query, { ...quote, remainingPermits: 0, cost: null, upkeepChange: null, restrictions: ['NO_CURRENT_PERMITS'] });
  const pageQuery: LandQuery = { kind: 'tiles', scope, afterEntityIndex: 22, limit: 1 };
  const page: LandStateV2 = { kind: 'tiles', scope, entries: [{ ...tile, owned: false, initial: false, center: { x: 4, z: -3 } }],
    remainingPermits: 0, nextAfterEntityIndex: 29 };
  requireLandState(pageQuery, page);
  assert.throws(() => requireLandState(pageQuery, { ...page, nextAfterEntityIndex: 30 }), { code: 'INVALID_GAME_RESULT' });
  assert.throws(() => requireLandState(pageQuery, quote), { code: 'INVALID_GAME_RESULT' });
});

test('购地选区报价按公布的最大选择数在普通 MCP 额度内', () => {
  const { outputSchema } = capabilities.find(row => row.id === 'progression.land.get')!;
  const max = (outputSchema.oneOf as { properties: { kind: { const: string }; selection?: { maxItems: number } } }[])
    .find(branch => branch.properties.kind.const === 'quote')!.properties.selection!.maxItems;
  const scope = { instanceId: '\u0000'.repeat(128), generation: '9223372036854775807' };
  const selection = Array.from({ length: max }, (_, index) => ({ entityIndex: 2147482000 + index, entityVersion: -2147483648 }));
  const quote: LandStateV2 = { kind: 'quote', scope, selection, remainingPermits: 2147483647, cash: 2000000000, cost: 2000000000,
    upkeepChange: -2147483648, selectionFingerprint: 'f'.repeat(64), restrictions: ['NO_CURRENT_PERMITS', 'NO_PERMITS_LEFT', 'INSUFFICIENT_PERMITS', 'INSUFFICIENT_FUNDS',
      'UNLIMITED_MONEY', 'MAP_TILES_UNLOCKED', 'QUOTE_UNVERIFIED'] };
  requireContract(schemaIds.LandStateV2, quote);
  requireLandState({ kind: 'quote', scope }, quote);
  measureJson({ jsonrpc: '2.0', id: '\u0000'.repeat(128), result: { structuredContent: quote,
    content: [{ type: 'text', text: JSON.stringify(quote) }] } }, probeLimits);
});

test('进度读取区分已生效许可、配置、成就资格和可归因来源', () => {
  const fixture = { kind: 'state', scope: { instanceId: 'progression-fixture', generation: '2' }, achievedMilestone: 3,
    currentXp: 5000, unlockAll: false, developmentPoints: 0,
    land: { registeredTiles: 529, ownedTiles: 73, startTiles: 9, remainingPermits: 2, unlockMapTiles: false }, milestoneRewards: null,
    tileExpansion: { provider: { kind: 'loaded', assetGuid: 'a'.repeat(32), assemblyVersion: '1.3.2.0', reviewedBuild: true },
      settings: { configuredUnlockMode: 'extraPermitsAtFinalMilestone', noStartingTiles: false, relockAllTiles: false, upkeepMultiplier: 0 },
      grantedStartingPermits: 31 },
    achievements: { gameEnabled: true, fixer: { kind: 'loaded', assetGuid: 'b'.repeat(32), assemblyVersion: '1.3.1.0', reviewedBuild: true },
      fixerMonitoring: false } };
  assert.deepEqual(requireProgression(fixture), fixture);
  assert.throws(() => requireProgression({ ...fixture, tileExpansion: { ...fixture.tileExpansion,
    provider: { ...fixture.tileExpansion.provider, reviewedBuild: false } } }), { code: 'INVALID_GAME_RESULT' });
  assert.throws(() => requireProgression({ ...fixture, achievements: { ...fixture.achievements,
    fixer: { kind: 'notLoaded' } } }), { code: 'INVALID_GAME_RESULT' });
  assert.throws(() => requireProgression(fixture, 'another-instance'), { code: 'INVALID_GAME_RESULT' });
});

async function call(client: Client, name: string, args: Record<string, unknown>) {
  const result = await client.callTool({ name, arguments: args }) as CallToolResult;
  assert.equal(result.content[0]?.type, 'text');
  const text = JSON.parse((result.content[0] as { text: string }).text);
  if (name === 'skylines_capability_describe' && !result.isError) {
    const description = result.structuredContent as { capabilityId: string; schemaRevision: string;
      inputSchema: { $id: string }; outputSchema: { $id: string } };
    assert.deepEqual(text, { capabilityId: description.capabilityId, schemaRevision: description.schemaRevision,
      inputSchemaId: description.inputSchema.$id, outputSchemaId: description.outputSchema.$id });
  } else {
    assert.deepEqual(text, result.structuredContent);
  }
  measureJson({ jsonrpc: '2.0', id: 42, result }, probeLimits);
  return result;
}

function errorCode(result: CallToolResult): string | undefined {
  return (result.structuredContent as { error?: { code?: string } }).error?.code;
}

function listedSchema(source: Readonly<Record<string, unknown>>) {
  if (!Array.isArray(source.oneOf)) return source;
  // SDK 2.4 adds the MCP object root. It is equivalent only because every
  // existing branch requires an object; retain and compare every source field.
  assert.equal(Object.hasOwn(source, 'type'), false);
  const branches = source.oneOf;
  assert.ok(Array.isArray(branches) && branches.length > 0);
  for (const branch of branches) assert.equal(branch.type, 'object');
  return { type: 'object', ...source };
}

async function verifyDescriptions(client: Client, descriptions: typeof capabilities) {
  for (const capability of descriptions) {
    const result = await call(client, 'skylines_capability_describe', { capabilityId: capability.id, schemaRevision: capability.schemaRevision });
    assert.notEqual(result.isError, true); requireContract(schemaIds.CapabilityDescription, result.structuredContent);
    assert.deepEqual(result.structuredContent, { capabilityId: capability.id, schemaRevision: capability.schemaRevision,
      inputSchema: capability.inputSchema, outputSchema: capability.outputSchema });
  }
}

async function exercise(client: Client, language: 'en' | 'zh-CN', descriptions: typeof capabilities = []) {
  let page = await client.request({ method: 'tools/list', params: {} });
  assert.ok(page.nextCursor, 'a catalogue above one setup reply advertises the next page');
  for (const name of [...localNames, 'skylines_context', 'skylines_city_overview'])
    assert.ok(page.tools.some(tool => tool.name === name), name + ' missing on the first tools/list page');
  const paged: typeof page.tools = [];
  while (true) {
    measureJson({ jsonrpc: '2.0', id: 1, result: page },
      { ...probeLimits, messageBytes: maximumToolPageBytes });
    paged.push(...page.tools);
    if (!page.nextCursor) break;
    assert.ok(paged.length < capabilities.length);
    page = await client.request({ method: 'tools/list', params: { cursor: page.nextCursor } });
  }
  await assert.rejects(client.listTools({ cursor: 'invalid-catalogue-cursor' }));
  // Product-discovery tests cover SDK aggregation on each transport.
  // The semantic lock pins the binding of every revision. Check the actual SDK projection against it.
  const byName = new Map(paged.map(tool => [tool.name, tool]));
  assert.equal(paged.length, capabilities.length);
  for (const capability of capabilities) {
    const { toolName, effect } = capability;
    const tool = byName.get(toolName);
    assert.ok(tool, toolName);
    assert.equal(tool.description, capability.description);
    assert.equal(tool.annotations?.readOnlyHint, effect === 'read');
    assert.equal(tool.annotations?.destructiveHint, effect === 'write');
    assert.equal(tool.annotations?.idempotentHint, effect === 'read');
    assert.deepEqual(tool.inputSchema, listedSchema(capability.inputSchema));
    assert.deepEqual(tool.outputSchema, listedSchema(capability.outputSchema));
  }
  await verifyDescriptions(client, descriptions);
  // Discovery and the full set of positive/negative guide calls together
  // exceed a single message window. Keep the production limit on both transports.
  await delay(probeLimits.windowMs);
  const found = await call(client, 'skylines_capability_search', { match: '  SAVES.  ', effect: 'read' });
  requireContract(schemaIds.CapabilitySearchResult, found.structuredContent);
  const { tools, nextOffset } = found.structuredContent as { tools: { id: string; effect: string }[]; nextOffset: number | null };
  assert.ok(tools.some(tool => tool.id === 'saves.list'));
  assert.ok(tools.every(tool => tool.effect === 'read'));
  assert.equal(nextOffset, null);
  const browse = await call(client, 'skylines_guidance_search', { limit: 8 });
  assert.notEqual(browse.isError, true);
  requireContract(schemaIds.GuidanceSearchResult, browse.structuredContent);
  const search = browse.structuredContent as { sourceKind: string; language: string; query: string; truncated: boolean; results: { guideId: string; revision: string }[] };
  assert.equal(search.sourceKind, 'productGuide'); assert.equal(search.language, 'en');
  assert.equal(search.query, ''); assert.equal(search.truncated, false);
  assert.deepEqual(search.results.map(item => item.guideId), guideTranslations.filter(item => item.language === 'en').map(item => item.guideId));
  const limited = await call(client, 'skylines_guidance_search', { limit: 1 });
  assert.equal((limited.structuredContent as { truncated: boolean }).truncated, true);
  assert.equal((limited.structuredContent as { results: unknown[] }).results.length, 1);
  // Exercise each full translation set on both transports, split by negotiated
  // version so a fast catalogue run stays inside the ordinary rate limit.
  for (const item of search.results) {
    const result = await call(client, 'skylines_guidance_get', { guideId: item.guideId, language });
    assert.notEqual(result.isError, true); requireContract(schemaIds.GuidanceDocument, result.structuredContent);
    const guide = result.structuredContent as { sourceKind: string; productVersion: string; language: string; revision: string };
    assert.equal(guide.sourceKind, 'productGuide'); assert.equal(guide.productVersion, productVersion);
    assert.equal(guide.language, language); assert.equal(guide.revision, item.revision);
  }
  const chinese = await call(client, 'skylines_guidance_search', { query: '规划', language: 'zh-CN' });
  assert.ok((chinese.structuredContent as { results: unknown[] }).results.length > 0);
  const transport = await call(client, 'skylines_guidance_search', { query: '停车', language: 'zh-CN' });
  assert.ok((transport.structuredContent as { results: { guideId: string }[] }).results.some(item => item.guideId === 'transport-observation'));
  for (const [query, language] of [['公交', 'zh-CN'], ['BUS', 'en']] as const) {
    const guide = await call(client, 'skylines_guidance_search', { query, language });
    const { results } = guide.structuredContent as { results: { guideId: string }[] };
    assert.equal(results[0]?.guideId, 'transport-observation');
    assert.ok(!results.some(item => item.guideId === 'operation-status' || item.guideId === 'module-runtime'));
    const found = await call(client, 'skylines_capability_search', { match: query, effect: 'read' });
    const { tools } = found.structuredContent as { tools: { id: string; effect: string }[] };
    assert.ok(tools.every(tool => tool.effect === 'read'));
    for (const id of ['transport.lines.list', 'transport.line.waypoints.get', 'transport.line.settings.get',
      'transport.line.vehicles.get', 'transport.stops.list']) assert.ok(tools.some(tool => tool.id === id), id);
  }
  for (const [query, language] of [['缺水', 'zh-CN'], ['water', 'en']] as const) {
    const guide = await call(client, 'skylines_guidance_search', { query, language, limit: 1 });
    assert.equal((guide.structuredContent as { results: { guideId: string }[] }).results[0]?.guideId, 'water-supply');
    const found = await call(client, 'skylines_capability_search', { match: query, effect: 'read' });
    const { tools } = found.structuredContent as { tools: { id: string }[] };
    for (const id of ['utilities.overview.get', 'buildings.infrastructure.get', 'utilities.edge.get'])
      assert.ok(tools.some(tool => tool.id === id), id);
  }
  const empty = await call(client, 'skylines_guidance_search', { query: 'no-such-public-guide-fixture' });
  assert.deepEqual((empty.structuredContent as { results: unknown[] }).results, []);
  for (const [name, args, code] of [
    ['skylines_guidance_get', { guideId: '../../private-file' }, 'GUIDANCE_NOT_FOUND'],
    ['skylines_capability_describe', { capabilityId: 'not.registered' }, 'CAPABILITY_NOT_FOUND'],
    ['skylines_capability_describe', { capabilityId: 'operations.get', schemaRevision: '4' }, 'CAPABILITY_REVISION_MISMATCH'],
  ] as const) assert.equal(errorCode(await call(client, name, args)), code);
  for (const [name, args] of [
    ['skylines_guidance_get', { guideId: 'getting-started', language: 'fr' }],
    ['skylines_guidance_search', { limit: 9 }],
    ['skylines_guidance_search', { query: 'x'.repeat(129) }],
    ['skylines_guidance_search', { query: 'x', execute: true }],
    ['skylines_capability_search', { offset: -1 }],
    ['skylines_capability_search', { effect: 'execute' }],
    ['skylines_capability_describe', { capabilityId: 'system.context', arguments: {} }],
  ] as const) assert.equal((await client.callTool({ name, arguments: args })).isError, true);
  const offline = await call(client, 'skylines_context', {});
  assert.equal(errorCode(offline), 'OFFLINE_FIXTURE');
  // A failed game attempt must not poison or silently rebind the public-data path.
  assert.notEqual((await call(client, 'skylines_guidance_get', { guideId: 'getting-started' })).isError, true);
}

async function withStdioClient(modern: boolean, check: (client: Client) => Promise<void>) {
  const client = new Client({ name: 'public-guide-test', version: '1' }, { capabilities: {}, versionNegotiation: { mode: modern ? { pin: '2026-07-28' } : 'legacy' } });
  try {
    await client.connect(new StdioClientTransport({ command: process.execPath,
      args: [fileURLToPath(new URL('./guidance-stdio-fixture.mjs', import.meta.url))], stderr: 'pipe' }));
    assert.equal(client.getNegotiatedProtocolVersion(), modern ? '2026-07-28' : '2025-11-25');
    await check(client);
  } finally { await client.close(); }
}

for (const modern of [false, true]) test(`公共tools-only指引/完整声明：进程stdio ${modern ? '2026' : '2025'}离线可读`, { timeout: 15000 }, async () => {
  await withStdioClient(modern, client => exercise(client, modern ? 'zh-CN' : 'en'));
  // The exhaustive describe pass uses separate connections. Large catalogues must
  // not make this fixture exceed the ordinary frame budget for a single session.
  const descriptions = capabilities.filter((_, index) => index % 2 === Number(modern));
  const batchSize = probeLimits.messagesPerWindow - 2; // Initialize and initialized.
  for (let start = 0; start < descriptions.length; start += batchSize)
    await withStdioClient(modern, client => verifyDescriptions(client, descriptions.slice(start, start + batchSize)));
});

for (const modern of [false, true]) test(`公共tools-only指引/完整声明：认证HTTP ${modern ? '2026' : '2025'}不调用游戏`, { timeout: 15000 }, async () => {
  let calls = 0;
  const token = randomBytes(32).toString('hex');
  const host = await startHttpHost({ game: { call: async () => { calls++; throw new GameClientError('OFFLINE_FIXTURE', 'The isolated game fixture is unavailable.'); }, close: async () => {} },
    authorization: { token, profileId: 'offline-public-guide', scopes: ['read'] }, port: 0 });
  const client = new Client({ name: 'public-guide-test', version: '1' }, { capabilities: {}, versionNegotiation: { mode: modern ? { pin: '2026-07-28' } : 'legacy' } });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    assert.equal(client.getNegotiatedProtocolVersion(), modern ? '2026-07-28' : '2025-11-25');
    // HTTP checks the complete paged catalogue and the affected declarations.
    await exercise(client, modern ? 'en' : 'zh-CN', capabilities.filter(capability => capability.id === 'operations.get' ||
      capability.id.startsWith('simulation.') || capability.id.startsWith('milestones.') || capability.id.startsWith('mods.')));
    const launchId = { requestId: 'b'.repeat(32) };
    assert.equal(errorCode(await call(client, 'skylines_game_launch_get', launchId)), 'UNAUTHORIZED');
    assert.equal(calls, 1, 'only the explicit context read reaches the game client');
  } finally { try { await client.close(); } finally { await host.close(); } }
  assert.deepEqual(host.usage(), { requests: 0, pipelines: 0, connections: 0, handlers: 0 });
});

test('HTTP 对游戏读取统一验证 Read 权限，内置指引保持可用', async () => {
  const token = randomBytes(32).toString('hex');
  let calls = 0;
  const host = await startHttpHost({ authorization: { token, profileId: 'control-only', scopes: ['control'] },
    game: { call: async () => { calls++; throw new Error('A denied tool reached the game.'); }, close: async () => {} }, port: 0 });
  const client = new Client({ name: 'game-scope-test', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    for (const [tool, args] of [
      ['skylines_context', {}],
      ['skylines_local_save_fingerprint', { metadataAssetId: 'a'.repeat(32), maximumBytes: 4096 }],
      ['skylines_continue_game_get', {}],
      ['skylines_system_resources_get', {}],
      ['skylines_new_game_maps_list', { cursor: null, limit: 4 }],
    ] as const) assert.equal(errorCode(await call(client, tool, args)), 'UNAUTHORIZED');
    assert.notEqual((await call(client, 'skylines_guidance_search', {})).isError, true);
    assert.equal(calls, 0);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('现场上下文按状态区分菜单、加载与城市，只接受同一来源的本地包指纹', async () => {
  const menu = { productVersion, contractVersion: '6', instanceId: 'context-fixture', catalogRevision: '1',
    gameState: 'menu', menuGeneration: '0', world: null };
  const loading = { ...menu, gameState: 'loading', menuGeneration: null };
  const world = { generation: '4', cityId: null, sourceSaveAssetId: null, sourceSaveProviderId: null, sourceSaveFingerprint: null };
  const ready = { ...loading, gameState: 'ready', world };
  const saved = { ...world, sourceSaveAssetId: 'b'.repeat(32), sourceSaveProviderId: 'local',
    sourceSaveFingerprint: { bytes: 75000, sha256: 'c'.repeat(64) } };
  let response: unknown;
  const server = createMcpServer({ game: { call: async () => response, close: async () => {} } });
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: 'context-test', version: '1' }, { capabilities: {} });
  try {
    await server.connect(serverTransport); await client.connect(clientTransport);
    for (response of [menu, loading, { ...loading, gameState: 'unavailable' }, ready, { ...ready, world: saved },
      { ...ready, world: { ...saved, sourceSaveProviderId: 'cloud:Steam', sourceSaveFingerprint: null } }])
      assert.deepEqual((await call(client, 'skylines_context', {})).structuredContent, response);
    for (response of [{ ...loading, world }, { ...ready, world: null }, { ...ready, menuGeneration: '1' },
      { ...menu, menuGeneration: null }, { ...menu, menuGeneration: '9223372036854775808' },
      { ...ready, world: { ...world, generation: '0' } },
      { ...ready, world: { ...world, sourceSaveProviderId: 'local' } },
      { ...ready, world: { ...saved, sourceSaveProviderId: 'cloud:Steam' } },
      { ...ready, world: { ...saved, sourceSaveFingerprint: { ...saved.sourceSaveFingerprint, sha256: 'x'.repeat(64) } } }])
      assert.equal(errorCode(await call(client, 'skylines_context', {})), 'INVALID_GAME_RESULT');
  } finally { try { await client.close(); } finally { await server.close(); } }
});

test('地图列表允许有后续的空页，并拒绝越过请求窗口的游标', async () => {
  const capabilityId = 'game.maps.list', schemaRevision = '4', toolName = 'skylines_new_game_maps_list';
  const extension = { filter: 'custom', selectedModeId: 'Registered mode' };
  const scope = { instanceId: 'new-game-list', generation: '1', gameState: 'menu' };
  const listVersion = 'a'.repeat(32);
  const cursor = { instanceId: scope.instanceId, generation: scope.generation, listVersion, offset: 8 };
  const query = { cursor, limit: 4 };
  const page = { kind: 'page', scope, listVersion, offset: cursor.offset, nextCursor: { ...cursor, offset: 12 }, entries: [], ...extension };
  let response: unknown = page;
  const server = createMcpServer({ game: { call: async (id, revision, args) => {
    assert.equal(id, capabilityId); assert.equal(revision, schemaRevision); assert.deepEqual(args, query);
    return response;
  }, close: async () => {} } });
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: 'save-list-test', version: '1' }, { capabilities: {} });
  try {
    await server.connect(serverTransport); await client.connect(clientTransport);
    const empty = await call(client, toolName, query);
    assert.deepEqual(empty.structuredContent, page);
    response = { ...page, nextCursor: { ...cursor, offset: 13 } };
    assert.equal(errorCode(await call(client, toolName, query)), 'INVALID_GAME_RESULT');
    response = { kind: 'unavailable', reason: 'LIST_CHANGED' };
    assert.deepEqual((await call(client, toolName, query)).structuredContent, response);
  } finally { try { await client.close(); } finally { await server.close(); } }
});

test('新建地图按需读取同页模式与主题，保留有界窗口和未知来源', async () => {
  const name = '\u0001'.repeat(128);
  const scope = { instanceId: name, generation: '9223372036854775807', gameState: 'menu' };
  const listVersion = 'a'.repeat(32) + '-' + 'b'.repeat(16) + '-' + 'c'.repeat(16);
  const nextCursor = { instanceId: scope.instanceId, generation: scope.generation, listVersion, offset: 8 };
  const query: { cursor: typeof nextCursor | null; limit: number; includeOptions: boolean } = { cursor: null, limit: 16, includeOptions: true };
  const ids = Array.from({ length: 8 }, (_, index) => index + name.slice(1));
  const entries = ids.map((_, index) => ({ metadataAssetId: index.toString(16).padStart(32, '0'),
    dataAssetId: 'a'.repeat(32), displayName: name, defaultThemeId: name, startingYear: 9999, locked: false, contentReady: true }));
  const page = { kind: 'page', scope, listVersion, filter: 'unknown', selectedModeId: name, offset: 0,
    nextCursor, entries, options: { modeIds: ids, themeIds: ids } };
  let response: unknown = page;
  const server = createMcpServer({ game: { call: async (id, revision, args) => {
    assert.equal(id, 'game.maps.list'); assert.equal(revision, '4'); assert.deepEqual(args, query);
    return response;
  }, close: async () => {} } });
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: 'new-game-options-test', version: '1' }, { capabilities: {} });
  try {
    await server.connect(serverTransport); await client.connect(clientTransport);
    assert.deepEqual((await call(client, 'skylines_new_game_maps_list', query)).structuredContent, page);
    for (const invalid of [{ ...page, options: undefined }, { ...page, nextCursor: { ...nextCursor, offset: 9 } },
      { ...page, entries: [...entries, entries[0]] }]) {
      response = invalid;
      assert.equal(errorCode(await call(client, 'skylines_new_game_maps_list', query)), 'INVALID_GAME_RESULT');
    }
    query.cursor = nextCursor;
    response = { ...page, offset: 8, nextCursor: null, entries: [], options: { modeIds: [], themeIds: null } };
    assert.deepEqual((await call(client, 'skylines_new_game_maps_list', query)).structuredContent, response);
    response = { ...page, offset: 8, nextCursor: null, entries: [], listVersion: 'b'.repeat(32) };
    assert.equal(errorCode(await call(client, 'skylines_new_game_maps_list', query)), 'INVALID_GAME_RESULT');
  } finally { try { await client.close(); } finally { await server.close(); } }
});

test('存档分页保留同名存档资料，验证下一页的作用域、版本和位置', async () => {
  const name = '\u0001'.repeat(128);
  const scope = { instanceId: 'fixture', generation: '3', gameState: 'menu' };
  const listVersion = 'a'.repeat(32);
  const offset = 13;
  const nextCursor = { instanceId: scope.instanceId, generation: scope.generation, listVersion, offset };
  let query: Record<string, unknown> = { cursor: null, limit: 16 };
  const page = { kind: 'page', scope, listVersion, offset: 0, nextCursor, entries: Array.from({ length: offset }, (_, index) => ({
      metadataAssetId: index.toString(16).padStart(32, '0'),
      cityId: 'playthrough-v1-' + index.toString(16).padStart(64, '0'), lastModified: '2026-12-01T08:00:00.0000000+08:00',
      displayName: name, cityName: name, autoSave: false, readOnly: index % 4 !== 3,
      cloudStorage: index % 2 === 0 ? 'Steam' : null,
      cloudCandidateVersion: index % 2 === 0 ? 'c'.repeat(64) : null,
      ...(index % 4 === 1 ? { referenceCandidateVersion: index === 1 ? 'd'.repeat(64) : null } : {}),
    })) };
  let response: unknown = page;
  const server = createMcpServer({ game: { call: async (id, revision, args) => {
    assert.equal(id, 'saves.list'); assert.equal(revision, '4'); assert.deepEqual(args, query);
    return response;
  }, close: async () => {} } });
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: 'local-save-list-test', version: '1' }, { capabilities: {} });
  try {
    await server.connect(serverTransport); await client.connect(clientTransport);
    assert.deepEqual((await call(client, 'skylines_saves_list', query)).structuredContent, page);
    query = { cursor: nextCursor, limit: 4 };
    const next = { ...nextCursor, offset: offset + 4 };
    const empty = { ...page, offset, nextCursor: next, entries: [] };
    response = empty;
    assert.deepEqual((await call(client, 'skylines_saves_list', query)).structuredContent, empty);
    const [cloud, reference, , local] = page.entries;
    const mixed = [{ ...cloud, cloudCandidateVersion: null }, { ...reference, referenceCandidateVersion: null },
      { ...local, readOnly: true }];
    response = { ...empty, entries: mixed };
    assert.deepEqual((await call(client, 'skylines_saves_list', query)).structuredContent, response);
    for (const invalid of [
      { ...empty, entries: mixed, nextCursor: { ...next, offset: offset + 2 } },
      { ...empty, entries: [{ ...cloud, referenceCandidateVersion: null }] },
      { ...empty, entries: [{ ...local, cloudCandidateVersion: cloud!.cloudCandidateVersion }] },
      { ...empty, entries: [{ ...reference, readOnly: false }] },
      { ...empty, entries: [{ ...reference, referenceCandidateVersion: 'z'.repeat(64) }] },
      { ...empty, entries: [{ ...cloud, cloudCandidateVersion: 'z'.repeat(64) }] },
      { ...empty, offset: offset - 1 },
      { ...empty, listVersion: 'b'.repeat(32), nextCursor: null },
      { ...empty, scope: { ...scope, generation: '4' }, nextCursor: null },
      { ...empty, nextCursor: { ...next, instanceId: 'other' } },
      { ...empty, nextCursor: { ...next, offset: offset + 5 } },
    ]) {
      response = invalid;
      assert.equal(errorCode(await call(client, 'skylines_saves_list', query)), 'INVALID_GAME_RESULT');
    }
    response = { kind: 'unavailable', reason: 'LIST_CHANGED' };
    assert.deepEqual((await call(client, 'skylines_saves_list', query)).structuredContent, response);
  } finally { try { await client.close(); } finally { await server.close(); } }
});

test('存档指纹只返回所选资产的确切版本和请求额度内的结果', async () => {
  const query = { metadataAssetId: 'a'.repeat(32), maximumBytes: 4096 };
  const found = { kind: 'found', metadataAssetId: query.metadataAssetId,
    scope: { gameState: 'menu', instanceId: 'fixture', generation: '1' },
    fingerprint: { bytes: 1024, sha256: 'b'.repeat(64) } };
  let response = found;
  const server = createMcpServer({ game: { call: async (id, revision, args) => {
    assert.equal(id, 'saves.local.fingerprint'); assert.equal(revision, '1'); assert.deepEqual(args, query);
    return response;
  }, close: async () => {} } });
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: 'save-fingerprint-test', version: '1' }, { capabilities: {} });
  try {
    await server.connect(serverTransport); await client.connect(clientTransport);
    assert.deepEqual((await call(client, 'skylines_local_save_fingerprint', query)).structuredContent, found);
    for (const invalid of [
      { ...found, metadataAssetId: 'c'.repeat(32) },
      { ...found, fingerprint: { ...found.fingerprint, bytes: 4097 } },
      { ...found, fingerprint: { ...found.fingerprint, sha256: 'B'.repeat(64) } },
    ]) {
      response = invalid;
      assert.equal(errorCode(await call(client, 'skylines_local_save_fingerprint', query)), 'INVALID_GAME_RESULT');
    }
  } finally { try { await client.close(); } finally { await server.close(); } }
});

test('空置地块读取区分待刷新与观察为空，并拒绝错绑格块及超额结果', async () => {
  const query = { scope: { instanceId: 'lot-city', generation: '42' }, blocks: [{ index: 23, version: 4 }, { index: 25, version: 7 }] };
  const empty = { kind: 'observed', roadEdge: null, partialReason: null, lots: [] };
  const result = { kind: 'lots', scope: query.scope, simulationFrame: 12,
    blocks: [{ block: query.blocks[0], observation: empty }, { block: query.blocks[1], observation: { kind: 'refreshPending' } }] };
  let next: unknown = result;
  const server = createMcpServer({ game: { call: async (id, revision, args) => {
    assert.equal(id, 'zoning.lots.get'); assert.equal(revision, '1'); assert.deepEqual(args, query); return next;
  }, close: async () => {} } });
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: 'zone-lot-reader', version: '1' }, { capabilities: {} });
  try {
    await server.connect(serverTransport); await client.connect(clientTransport);
    const read = () => call(client, 'skylines_zoning_lots_get', query);
    assert.deepEqual((await read()).structuredContent, result);
    for (const response of [
      { ...result, scope: { ...result.scope, generation: '43' } },
      { ...result, blocks: [...result.blocks].reverse() },
      { ...result, blocks: result.blocks.map(({ block }) => ({ block, observation: { ...empty, lots: Array.from({ length: 33 }, () => ({
        column: -2, row: 0, widthCells: 3, depthCells: 3, zoneType: 17, ceilingY: null, cornerLeft: true, cornerRight: false,
        corners: [{ x: 0, z: 0 }, { x: 24, z: 0 }, { x: 24, z: 24 }, { x: 0, z: 24 }],
      })) } })) },
    ]) {
      next = response;
      assert.equal(errorCode(await read()), 'INVALID_GAME_RESULT');
    }
  } finally { try { await client.close(); } finally { await server.close(); } }
});

test('可生长资产回读绑定原地块、候选组版本及尺寸，即使角位不匹配也保留合适资产', async () => {
  const query = { scope: { instanceId: 'lot-city', generation: '42' }, block: { index: 23, version: 4 },
    lot: { column: -2, row: 0, widthCells: 7, depthCells: 2, zoneType: 17 }, page: { offset: 16, version: 'a'.repeat(64) } };
  const asset = { prefab: { index: 51, version: 3 }, name: '原版匹配资产', theme: null, widthCells: 6, depthCells: 2,
    heightMeters: 20, leftAccess: false, rightAccess: true, storage: false, locked: false, contentAvailable: null };
  const result = { kind: 'page', scope: query.scope, block: query.block, lot: query.lot, offset: 16, total: 17, version: query.page.version,
    next: null, zone: { prefab: { index: 41, version: 2 }, name: '混合风格分区', theme: 'European', category: 'residential',
      density: 'medium', locked: false, contentAvailable: true }, heightAllowanceMeters: 20,
    simulationFrame: 12, cornerLeft: true, cornerRight: false, roadInputsReady: false, assets: [asset] };
  let next: unknown = result;
  const server = createMcpServer({ game: { call: async (id, revision, args) => {
    assert.equal(id, 'zoning.lot.assets.list'); assert.equal(revision, '1'); assert.deepEqual(args, query); return next;
  }, close: async () => {} } });
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: 'zone-lot-assets', version: '1' }, { capabilities: {} });
  try {
    await server.connect(serverTransport); await client.connect(clientTransport);
    const read = () => call(client, 'skylines_zoning_lot_assets_list', query);
    assert.deepEqual((await read()).structuredContent, result);
    for (const response of [
      { ...result, version: 'b'.repeat(64) }, { ...result, lot: { ...result.lot, column: 0 } },
      { ...result, next: { offset: 17, version: result.version } }, { ...result, heightAllowanceMeters: 19 },
      { ...result, assets: [{ ...asset, widthCells: 8 }] },
    ]) {
      next = response;
      assert.equal(errorCode(await read()), 'INVALID_GAME_RESULT');
    }
    next = { kind: 'unavailable', reason: 'CATALOG_CHANGED' };
    assert.deepEqual((await read()).structuredContent, next);
  } finally { try { await client.close(); } finally { await server.close(); } }
});

test('地块建筑回读核对原位置、加载和实建引用，保留在建及部分结果', async () => {
  const query = { scope: { instanceId: 'lot-fixture', generation: '42' }, block: { index: 23, version: 4 },
    lot: { column: -2, row: 0, widthCells: 7, depthCells: 2, zoneType: 17 },
    corners: [{ x: 0, z: 0 }, { x: 56, z: 0 }, { x: 56, z: 16 }, { x: 0, z: 16 }] };
  const building = { entity: { index: 91, version: 2 }, prefab: { index: 40, version: 1 },
    baseY: 13, underConstruction: true, roadEdge: null, declaredZoneType: 17 };
  const result = { kind: 'site', ...query, simulationFrame: 72, partialReason: 'WORK_LIMIT', buildings: [building] };
  let response: unknown = result;
  const server = createMcpServer({ game: { call: async (id, revision, args) => {
    assert.equal(id, 'zoning.lot.buildings.get'); assert.equal(revision, '1'); assert.deepEqual(args, query);
    return response;
  }, close: async () => {} } });
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: 'lot-building-reader', version: '1' }, { capabilities: {} });
  try {
    await server.connect(serverTransport); await client.connect(clientTransport);
    const read = () => call(client, 'skylines_zoning_lot_buildings_get', query);
    assert.deepEqual((await read()).structuredContent, result);
    for (const invalid of [
      { ...result, scope: { ...query.scope, generation: '43' } },
      { ...result, block: { ...query.block, version: 5 } },
      { ...result, corners: [...query.corners].reverse() },
      { ...result, buildings: [building, building] },
    ]) {
      response = invalid;
      assert.equal(errorCode(await read()), 'INVALID_GAME_RESULT');
    }
    response = { kind: 'unavailable', reason: 'SITE_CHANGED' };
    assert.deepEqual((await read()).structuredContent, response);
  } finally { try { await client.close(); } finally { await server.close(); } }
});

test('建筑需求保留零值、缺失分数和仓储指数，拒绝跨加载回包', async () => {
  const query = { scope: { instanceId: 'demand-fixture', generation: '42' } };
  const observed = { kind: 'demand', scope: query.scope, simulationFrame: 184,
    residential: { low: 0, medium: 100, high: null }, commercial: 24, industrial: null, office: 41, storageBuildingIndex: 248 };
  let response: unknown = observed;
  let gameCalls = 0;
  let authenticated = query.scope.instanceId;
  const server = createMcpServer({ game: { get instanceId() { return authenticated; }, call: async (id, revision, args) => {
    gameCalls++;
    assert.equal(id, 'city.demand.get'); assert.equal(revision, '1'); assert.deepEqual(args, query);
    return response;
  }, close: async () => {} } });
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: 'city-demand-reader', version: '1' }, { capabilities: {} });
  try {
    await server.connect(serverTransport); await client.connect(clientTransport);
    const read = () => call(client, 'skylines_city_demand_get', query);
    assert.equal(errorCode(await call(client, 'skylines_city_demand_get', { scope: { ...query.scope, generation: '042' } })), 'INVALID_ARGUMENT');
    assert.equal(gameCalls, 0);
    assert.deepEqual((await read()).structuredContent, observed);
    authenticated = 'different-game';
    assert.equal(errorCode(await read()), 'INVALID_GAME_RESULT');
    authenticated = query.scope.instanceId;
    for (const invalid of [
      { ...observed, scope: { ...query.scope, generation: '43' } },
      { ...observed, scope: { ...query.scope, instanceId: 'other-game' } },
      { ...observed, commercial: 101 },
      { ...observed, storageBuildingIndex: -1 },
    ]) {
      response = invalid;
      assert.equal(errorCode(await read()), 'INVALID_GAME_RESULT');
    }
    response = { kind: 'unavailable', reason: 'LOADING' };
    assert.deepEqual((await read()).structuredContent, response);
  } finally { try { await client.close(); } finally { await server.close(); } }
});

test('继续游戏预览区分存档城市和运行会话，并核对回包作用域', async () => {
  const running = { kind: 'runningGame', scope: { instanceId: 'fixture', generation: '3', gameState: 'ready' },
    cityId: 'city-b', cityName: 'City B', mapName: 'Map B', sourceSaveAssetId: 'b'.repeat(32),
    sourceSaveProviderId: 'cloud:Steam', selectedSimulationSpeed: 0 };
  const saved = { kind: 'savedGame', scope: { ...running.scope, gameState: 'menu' }, save: {
    metadataAssetId: 'a'.repeat(32), candidateVersion: 'b'.repeat(64), versionUnavailableReason: null, displayName: 'Save', cityId: 'city-a',
    cityName: running.cityName, mapName: 'Map A', gameMode: 'Normal', autoSave: true, readOnly: false, storage: 'local', cloudStorage: null,
    lastModified: '2026-12-01T08:00:00.0000000', population: 1000, treasury: 100, simulationDate: null, contentReady: true,
  } };
  let response: unknown = running;
  const server = createMcpServer({ game: { call: async (id, revision, args) => {
    assert.equal(id, 'saves.continue.get'); assert.equal(revision, '6'); assert.deepEqual(args, {});
    return response;
  }, close: async () => {} } });
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: 'continue-preview-test', version: '1' }, { capabilities: {} });
  try {
    await server.connect(serverTransport); await client.connect(clientTransport);
    assert.deepEqual((await call(client, 'skylines_continue_game_get', {})).structuredContent, running);
    response = saved;
    assert.deepEqual((await call(client, 'skylines_continue_game_get', {})).structuredContent, saved);
    const cloud = { ...saved, save: { ...saved.save, autoSave: false, readOnly: true, storage: 'cloud', cloudStorage: 'Steam',
      candidateVersion: null, versionUnavailableReason: 'LAST_SAVE_READ_ONLY' } };
    response = cloud;
    assert.deepEqual((await call(client, 'skylines_continue_game_get', {})).structuredContent, cloud);
    response = { ...cloud, save: { ...cloud.save, cloudStorage: null } };
    assert.deepEqual((await call(client, 'skylines_continue_game_get', {})).structuredContent, response);
    response = { ...saved, save: { ...saved.save, candidateVersion: null, versionUnavailableReason: 'CANDIDATE_VERSION_UNAVAILABLE' } };
    assert.deepEqual((await call(client, 'skylines_continue_game_get', {})).structuredContent, response);
    for (const invalid of [
      { ...cloud.save, candidateVersion: saved.save.candidateVersion },
      { ...saved.save, candidateVersion: null },
      { ...saved.save, candidateVersion: 'z'.repeat(64) },
      { ...cloud.save, readOnly: false },
    ]) {
      response = { ...saved, save: invalid };
      assert.equal(errorCode(await call(client, 'skylines_continue_game_get', {})), 'INVALID_GAME_RESULT');
    }
    response = { ...cloud, save: { ...cloud.save, storage: 'local' } };
    assert.equal(errorCode(await call(client, 'skylines_continue_game_get', {})), 'INVALID_GAME_RESULT');
    response = { ...saved, save: { ...saved.save, cityId: null } };
    assert.deepEqual((await call(client, 'skylines_continue_game_get', {})).structuredContent, response);
    response = { ...running, scope: { ...running.scope, gameState: 'menu' } };
    assert.equal(errorCode(await call(client, 'skylines_continue_game_get', {})), 'INVALID_GAME_RESULT');
  } finally { try { await client.close(); } finally { await server.close(); } }
});

test('任务检查点的起始位置不受发现等待和传输改写影响', async () => {
  const read = bindGameRead(capabilities.find(item => item.id === 'tasks.resume.get')!)!;
  const request = { taskId: 'task-one', checkpointPage: { afterOperationId: 'save-b' } };
  const pending = read({ instanceId: 'fixture', call: async (_, _revision, args) => {
    await Promise.resolve();
    const page = (args as typeof request).checkpointPage;
    assert.equal(page.afterOperationId, 'save-b');
    page.afterOperationId = 'save-a';
    const checkpoint = { operationId: 'save-b', metadataAssetId: 'a'.repeat(32),
      fingerprint: { bytes: 128, sha256: 'c'.repeat(64) } };
    return { kind: 'found', taskId: 'task-one', goalRevision: 2, controlVersion: 1, activity: 'open',
      latestSaveOperationId: 'save-b', loadBinding: 'current', current: { instanceId: 'fixture', generation: '3', state: 'ready' },
      taskOriginRelation: 'sameCity', save: { kind: 'verified', ...checkpoint, boundGoalRevision: 1,
        currentVersionMatch: 'differentAsset', taskOriginRelation: 'sameLoad' },
      checkpointPage: { nextAfterOperationId: null, items: [{ ...checkpoint, name: 'Previous save', goalRevision: 1 }] } };
  } }, request, new AbortController().signal);
  request.checkpointPage.afterOperationId = 'save-c';
  await assert.rejects(pending, { code: 'INVALID_GAME_RESULT' });
});

test('任务接续回包必须对应原任务和所选保存回执', async () => {
  const query = { taskId: 'task-one', saveOperationId: 'save-one' };
  const found = { kind: 'found', taskId: query.taskId, goalRevision: 2, controlVersion: 1, activity: 'open',
    latestSaveOperationId: 'save-two', loadBinding: 'needsRecheck',
    current: { instanceId: 'fixture', generation: '3', state: 'ready' }, taskOriginRelation: 'sameCity',
    save: { kind: 'verified', operationId: query.saveOperationId, metadataAssetId: 'a'.repeat(32),
      taskOriginRelation: 'sameLoad', currentVersionMatch: 'exact', boundGoalRevision: 1,
      fingerprint: { bytes: 1024, sha256: 'b'.repeat(64) } } };
  let response: unknown = found;
  let expectedQuery: { taskId: string; saveOperationId?: string; checkpointPage?: { afterOperationId?: string } } = query;
  const server = createMcpServer({ game: { instanceId: 'fixture', call: async (id, revision, args) => {
    assert.equal(id, 'tasks.resume.get'); assert.equal(revision, '6'); assert.deepEqual(args, expectedQuery);
    return response;
  }, close: async () => {} } });
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: 'task-resume-test', version: '1' }, { capabilities: {} });
  try {
    await server.connect(serverTransport); await client.connect(clientTransport);
    assert.deepEqual((await call(client, 'skylines_task_resume_get', query)).structuredContent, found);
    const adopted = { ...found, loadBinding: 'current' };
    response = adopted;
    assert.deepEqual((await call(client, 'skylines_task_resume_get', query)).structuredContent, adopted);
    const otherSave = { ...found, loadBinding: 'verifiedCheckpoint',
      save: { ...found.save, currentVersionMatch: 'differentAsset' } };
    response = otherSave;
    assert.deepEqual((await call(client, 'skylines_task_resume_get', query)).structuredContent, otherSave);
    for (const invalid of [{ ...found, current: { ...found.current, instanceId: 'old-instance' } },
      { ...found, current: { ...found.current, generation: '003' } },
      { ...found, save: { ...found.save, fingerprint: { ...found.save.fingerprint, sha256: 'Z'.repeat(64) } } },
      { ...found, taskId: 'other-task' }, { ...found, save: { ...found.save, operationId: 'other-save' } },
      { ...found, save: null }, { ...adopted, current: { ...found.current, state: 'loading' } },
      { ...adopted, taskOriginRelation: 'differentCity' }, { ...found, activity: 'stopped', loadBinding: 'verifiedCheckpoint' }]) {
      response = invalid;
      assert.equal(errorCode(await call(client, 'skylines_task_resume_get', query)), 'INVALID_GAME_RESULT');
    }
    expectedQuery = { taskId: query.taskId };
    response = found;
    assert.deepEqual((await call(client, 'skylines_task_resume_get', expectedQuery)).structuredContent, found);
    const assetOnly = { ...found, save: { ...found.save, currentVersionMatch: 'assetOnly' } };
    response = assetOnly;
    assert.deepEqual((await call(client, 'skylines_task_resume_get', expectedQuery)).structuredContent, assetOnly);
    const confirmed = { ...found, loadBinding: 'verifiedCheckpoint',
      save: { ...found.save, boundGoalRevision: found.goalRevision } };
    response = confirmed;
    assert.deepEqual((await call(client, 'skylines_task_resume_get', expectedQuery)).structuredContent, confirmed);
    for (const invalid of [
      { ...assetOnly, loadBinding: 'verifiedCheckpoint' },
      { ...found, loadBinding: 'verifiedCheckpoint' },
      { ...found, taskOriginRelation: 'differentCity' },
      { ...assetOnly, current: { ...assetOnly.current, state: 'loading' } },
      { ...assetOnly, save: { ...assetOnly.save, boundGoalRevision: null } },
      { ...found, save: { ...found.save, currentVersionMatch: 'differentVersion' } },
    ]) {
      response = invalid;
      assert.equal(errorCode(await call(client, 'skylines_task_resume_get', expectedQuery)), 'INVALID_GAME_RESULT');
    }
    const checkpoint = { operationId: found.save.operationId, name: 'Old checkpoint', metadataAssetId: found.save.metadataAssetId,
      goalRevision: 1, fingerprint: found.save.fingerprint };
    const current = { ...checkpoint, operationId: found.latestSaveOperationId, name: 'New checkpoint', goalRevision: 2 };
    const listed = { ...found, checkpointPage: { items: [checkpoint, current], nextAfterOperationId: null } };
    expectedQuery = { taskId: query.taskId, checkpointPage: {} };
    response = listed;
    assert.deepEqual((await call(client, 'skylines_task_resume_get', expectedQuery)).structuredContent, listed);
    for (const invalid of [found, ...[
      { items: [current, checkpoint], nextAfterOperationId: null },
      { items: [checkpoint, checkpoint], nextAfterOperationId: null },
      { items: [checkpoint, { ...current, goalRevision: 3 }], nextAfterOperationId: null },
      { items: [{ ...checkpoint, fingerprint: { ...checkpoint.fingerprint, bytes: 2048 } }, current], nextAfterOperationId: null },
      { ...listed.checkpointPage, nextAfterOperationId: current.operationId },
    ].map(checkpointPage => ({ ...found, checkpointPage }))]) {
      response = invalid;
      assert.equal(errorCode(await call(client, 'skylines_task_resume_get', expectedQuery)), 'INVALID_GAME_RESULT');
    }
    const longName = '\u0001'.repeat(128);
    const items = [checkpoint, current, ...Array.from({ length: 6 }, (_, index) => ({
      ...current, operationId: 'save-z' + index + longName.slice(0, 121), name: longName,
    }))];
    const afterOperationId = items[7]!.operationId;
    const fullPage = { ...found, checkpointPage: { items, nextAfterOperationId: afterOperationId } };
    response = fullPage;
    assert.deepEqual((await call(client, 'skylines_task_resume_get', expectedQuery)).structuredContent, fullPage);
    expectedQuery = { taskId: query.taskId, checkpointPage: { afterOperationId } };
    const finalPage = { ...found, checkpointPage: {
      items: [{ ...current, operationId: 'save-z6', name: longName }], nextAfterOperationId: null,
    } };
    response = finalPage;
    assert.deepEqual((await call(client, 'skylines_task_resume_get', expectedQuery)).structuredContent, finalPage);
    response = fullPage;
    assert.equal(errorCode(await call(client, 'skylines_task_resume_get', expectedQuery)), 'INVALID_GAME_RESULT');
    expectedQuery = { taskId: query.taskId };
    response = listed;
    assert.equal(errorCode(await call(client, 'skylines_task_resume_get', expectedQuery)), 'INVALID_GAME_RESULT');
  } finally { try { await client.close(); } finally { await server.close(); } }
});

test('异步连接期间保留已验证的分区边界和原提交键', async () => {
  const capability = capabilities.find(c => c.id === 'zoning.paint')!;
  const input = { submissionKey: { writeContextId: 'fixture', requestId: 'original' },
    selection: { scope: { instanceId: 'fixture', generation: '1' }, target: null,
      points: [{ x: 0, z: 0 }, { x: 24, z: 0 }, { x: 24, z: 16 }] }, candidateVersion: 'a'.repeat(64) };
  assert.ok(capability.validateInput(input).valid);
  const expected = structuredClone(input);
  let sent: unknown;
  const handler = createToolHandlers({ game: { async call(_id, _revision, args) {
    await Promise.resolve();
    sent = args;
    return { submissionKey: expected.submissionKey, operationId: 'op', acceptance: 'pending' };
  } } }, (_value, isError) => isError)(capability);
  const pending = handler(input, { mcpReq: { id: 1, signal: new AbortController().signal } });
  input.selection.points[1]!.x = 200;
  input.submissionKey.requestId = 'changed';
  assert.equal(await pending, false);
  assert.deepEqual(sent, expected);
});

for (const [capability, expectedRevision, tool, input] of [
  ['saves.create', '3', 'skylines_save_create', { name: 'New local save', maximumBytes: 4096, capturePreview: true,
    task: { taskId: 'task-one', goalRevision: 2, controlVersion: 1 } }],
  ['zoning.paint', '1', 'skylines_zoning_paint', { selection: { scope: { instanceId: 'fixture', generation: '1' }, target: null,
    points: [{ x: 0, z: 0 }, { x: 24.125, z: 0 }, { x: 24.125, z: 16 }] }, candidateVersion: 'a'.repeat(64) }],
  ['network.road.build', '1', 'skylines_road_build', { candidate: { scope: { instanceId: 'fixture', generation: '1' },
    asset: { index: 7, version: 2, nativeId: 'fixture-road' }, start: { kind: 'ground', x: 10, z: 20 },
    end: { kind: 'ground', x: 126.5, z: 20 } }, candidateVersion: 'a'.repeat(64) }],
  ['network.road.zoning.set', '2', 'skylines_road_zoning_set', { candidate: { scope: { instanceId: 'fixture', generation: '1' },
    edge: { index: 7, version: 2 }, enabledSides: 'left' }, candidateVersion: 'a'.repeat(64), expectedNetAmount: -75 }],
] as const) test(`${capability} 回执按原键关联，错误保留查询身份和提交不确定性`, async () => {
  const query = { ...input, submissionKey: { writeContextId: 'fixture', requestId: 'original' } };
  let echoWrongKey = false;
  const server = createMcpServer({ game: { call: async (id, revision, args) => {
    assert.equal(id, capability); assert.equal(revision, expectedRevision); assert.deepEqual(args, query);
    const forwarded = (args as { submissionKey: { requestId: string } }).submissionKey;
    if (echoWrongKey) forwarded.requestId = 'other';
    return { acceptance: 'pending', operationId: echoWrongKey ? 'other-operation' : 'original-operation', submissionKey: forwarded };
  }, close: async () => {} } });
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: 'mutation-receipt-test', version: '1' }, { capabilities: {} });
  try {
    await server.connect(serverTransport); await client.connect(clientTransport);
    const admitted = await call(client, tool, query);
    assert.deepEqual(admitted.structuredContent, { acceptance: 'pending', operationId: 'original-operation', submissionKey: query.submissionKey });
    echoWrongKey = true;
    const rejected = await call(client, tool, query);
    assert.equal(errorCode(rejected), 'INVALID_GAME_RESULT');
    const { error } = rejected.structuredContent as { error: { selector: unknown; mayHaveApplied: boolean; operationId?: string } };
    assert.deepEqual(error.selector, { kind: 'submissionKey', submissionKey: query.submissionKey });
    assert.equal(error.mayHaveApplied, true);
    assert.equal(error.operationId, undefined);
  } finally { try { await client.close(); } finally { await server.close(); } }
});

test('覆盖恢复只接收原操作的回执，断点保留原查询身份', async () => {
  const query = { operationId: 'original-overwrite', writeContextId: 'fixture' };
  let operationId = query.operationId;
  let mutateRequest = false;
  const server = createMcpServer({ game: { call: async (id, revision, args) => {
    assert.equal(id, 'saves.overwrite.recover'); assert.equal(revision, '1'); assert.deepEqual(args, query);
    if (mutateRequest) Object.assign(args, { operationId });
    return { operationId, status: 'pending' };
  }, close: async () => {} } });
  const [input, output] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: 'save-recovery-receipt', version: '1' }, { capabilities: {} });
  try {
    await server.connect(output); await client.connect(input);
    assert.deepEqual((await call(client, 'skylines_save_overwrite_recover', query)).structuredContent, { operationId, status: 'pending' });
    operationId = 'another-save';
    const rejected = await call(client, 'skylines_save_overwrite_recover', query);
    assert.equal(errorCode(rejected), 'INVALID_GAME_RESULT');
    const { error } = rejected.structuredContent as { error: { selector: unknown; operationId?: string } };
    assert.deepEqual(error.selector, { kind: 'operationId', operationId: query.operationId });
    assert.equal(error.operationId, query.operationId);
    mutateRequest = true;
    const changed = await call(client, 'skylines_save_overwrite_recover', query);
    assert.equal(errorCode(changed), 'INVALID_GAME_RESULT');
    assert.deepEqual(changed.structuredContent, rejected.structuredContent);
  } finally { try { await client.close(); } finally { await server.close(); } }
});

test('云档与参考档经公开 MCP 保留所选来源、候选版本和原提交键', async () => {
  const submissionKey = { writeContextId: 'menu-scope', requestId: 'selected-cloud-save' };
  const selection = { metadataAssetId: 'a'.repeat(32), fingerprint: null };
  const queries = [
    { ...selection, submissionKey, cloudStorage: 'Steam', cloudCandidateVersion: 'd'.repeat(64) },
    { ...selection, submissionKey: { ...submissionKey, requestId: 'selected-reference-save' }, referenceCandidateVersion: 'e'.repeat(64) },
  ] as const;
  let query: (typeof queries)[number] = queries[0];
  const server = createMcpServer({ game: { call: async (id, revision, args) => {
    assert.equal(id, 'saves.reopen'); assert.equal(revision, '5'); assert.deepEqual(args, query);
    return { acceptance: 'confirmed', operationId: 'chosen-load', submissionKey: query.submissionKey };
  }, close: async () => {} } });
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: 'cloud-save-test', version: '1' }, { capabilities: {} });
  try {
    await server.connect(serverTransport); await client.connect(clientTransport);
    for (query of queries)
      assert.deepEqual((await call(client, 'skylines_save_reopen', query)).structuredContent,
        { acceptance: 'confirmed', operationId: 'chosen-load', submissionKey: query.submissionKey });
  } finally { try { await client.close(); } finally { await server.close(); } }
});

test('中英文限帧推进检索直接给出所有必填参数和取消入口', () => {
  const local = new LocalReads(capabilities, productVersion);
  const search = local.resolve(capabilities.find(c => c.id === 'guidance.search')!)!;
  const advance = capabilities.find(c => c.id === 'simulation.advance')!;
  const cancel = capabilities.find(c => c.id === 'simulation.advance.cancel')!;
  const required = advance.inputSchema.required;
  assert.ok(Array.isArray(required));
  for (const [query, language] of [['限帧推进', 'zh-CN'], ['bounded advance', 'en']] as const) {
    const { results } = search({ query, language, limit: 1 }) as GuidanceSearchResult;
    const guide = guideTranslations.find(g => g.language === language && g.guideId === results[0]?.guideId);
    assert.ok(guide);
    const instruction = guide.bodyMarkdown.split('\n').find(line => line.includes('`' + advance.toolName + '`'));
    assert.ok(instruction);
    for (const field of required) assert.ok(instruction.includes('`' + field + '`'), field);
    assert.ok(guide.bodyMarkdown.includes(cancel.toolName));
  }
});

test('检索按当前连接过滤再分页，保留工具次序，不泄露隐藏能力', () => {
  const search = capabilities.find(entry => entry.id === 'capabilities.search')!;
  const subset = capabilities.filter(entry => entry.id !== 'saves.overwrite');
  const read = new LocalReads(subset, '0.0.1').resolve(search)!;
  const ids: string[] = [];
  let offset: number | null = 0;
  do {
    const page = read({ effect: 'write', offset }) as { tools: { id: string }[]; nextOffset: number | null };
    requireContract(schemaIds.CapabilitySearchResult, page);
    ids.push(...page.tools.map(tool => tool.id));
    offset = page.nextOffset;
    if (offset !== null) assert.ok(page.tools.length === 12 && offset === ids.length && ids.length < subset.length);
  } while (offset !== null);
  assert.deepEqual(ids, subset.filter(entry => entry.effect === 'write').map(entry => entry.id));
  assert.deepEqual(read({ match: 'skylines_save_overwrite', effect: 'read' }), { tools: [], nextOffset: null });
});

test('本地处理器精确绑定；共享工作预算及本地结果错误不回退到游戏', async () => {
  const local = capabilities.find(capability => capability.id === 'guidance.search')!;
  for (const change of [{ schemaRevision: '2' }, { effect: 'write' as const }, { inputId: schemaIds.Empty }, { outputId: schemaIds.ContextV6 }, { toolName: 'other' }]) {
    assert.throws(() => createMcpServer({ game: { call: async () => { throw new Error('not reachable'); }, close: async () => {} }, capabilities: [{ ...local, ...change }] }));
  }
  const subset = new LocalReads([local], '0.0.1');
  assert.equal(subset.resolve(capabilities[0]!), undefined, 'game capability has no implicit local implementation');
  assert.throws(() => new LocalReads([local, local], '0.0.1'));
  const describe = capabilities.find(capability => capability.id === 'capabilities.describe')!;
  const describeSubset = new LocalReads([describe], '0.0.1').resolve(describe)!;
  assert.throws(() => describeSubset({ capabilityId: 'system.context' }),
    error => error instanceof GameClientError && error.code === 'CAPABILITY_NOT_FOUND',
    'a declared product capability hidden on this connection is not exposed by describe');
  let calls = 0;
  const work = new WorkBudget(1);
  const server = createMcpServer({ capabilities: [local], workBudget: work,
    game: { call: async () => { calls++; return {}; }, close: async () => {} } });
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: 'guide-budget', version: '1' }, { capabilities: {} });
  try {
    await server.connect(serverTransport); await client.connect(clientTransport);
    const release = work.acquire();
    try { assert.equal(errorCode(await call(client, local.toolName, {})), 'BUSY'); } finally { release(); }
    const mcp = await call(client, local.toolName, {});
    assert.notEqual(mcp.isError, true);
    const cli = await runCli(['call', local.id], async () => assert.fail('local CLI must not open the game client'),
      new AbortController().signal);
    assert.deepEqual(cli, { exitCode: 0, body: { ok: true, tool: local.toolName, result: mcp.structuredContent } });
    assert.equal(work.active, 0); assert.equal(calls, 0);
  } finally { await client.close(); await server.close(); }
  const invalid = createMcpServer({ capabilities: [{ ...local, validateOutput: () => ({ valid: false, issues: [] }) }],
    game: { call: async () => { calls++; return {}; }, close: async () => {} } });
  const [input, output] = InMemoryTransport.createLinkedPair();
  const reader = new Client({ name: 'guide-invalid', version: '1' }, { capabilities: {} });
  try {
    await invalid.connect(output); await reader.connect(input);
    assert.equal(errorCode(await call(reader, local.toolName, {})), 'INVALID_LOCAL_RESULT'); assert.equal(calls, 0);
  } finally { await reader.close(); await invalid.close(); }
});

test('本地读取拒绝超出响应预算；发送前取消不进入游戏且实际工作归零', async () => {
  let calls = 0;
  const work = new WorkBudget(1);
  const server = createMcpServer({ workBudget: work, limits: { ...probeLimits, messageBytes: 1024 },
    game: { call: async () => { calls++; return {}; }, close: async () => {} } });
  const [input, output] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: 'guide-limit', version: '1' }, { capabilities: {} });
  try {
    await server.connect(output); await client.connect(input);
    const abort = new AbortController(); abort.abort();
    await assert.rejects(client.callTool({ name: 'skylines_guidance_get', arguments: { guideId: 'getting-started' } }, { signal: abort.signal }));
    assert.equal(work.active, 0);
    const result = await call(client, 'skylines_guidance_get', { guideId: 'getting-started' });
    assert.equal(result.isError, true); assert.equal(errorCode(result), 'LOCAL_READ_FAILURE');
    assert.equal(Object.hasOwn((result.structuredContent as { error: object }).error, 'mayHaveApplied'), false);
    assert.equal(calls, 0); assert.equal(work.active, 0);
  } finally { await client.close(); await server.close(); }
});
