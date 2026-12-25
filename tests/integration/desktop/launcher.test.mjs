import test from 'node:test';
import assert from 'node:assert/strict';
import { randomBytes, createHash } from 'node:crypto';
import { mkdir, mkdtemp, copyFile, cp, chmod, writeFile, readFile, readlink, realpath, link, readdir, rename, symlink, unlink, rmdir } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { spawn, spawnSync, execFileSync } from 'node:child_process';
import { once } from 'node:events';
import { createServer } from 'node:http';
import { createConnection } from 'node:net';
import { createRequire } from 'node:module';
import { createInterface } from 'node:readline';
import { readContractSchemas } from '../../../tools/contracts/schemas.mjs';
import { nodeRuntimeExecutable, verifyNodeRuntime } from '../../../tools/release/runtime-inputs.mjs';
import { currentMixedHistoryRevision, runHistoryProbe } from './history-probe.mjs';

const root = resolve(import.meta.dirname, '../../..');
const productCapabilities = JSON.parse(await readFile(join(root, 'contracts/capabilities.json'), 'utf8')).capabilities;
const productToolNames = productCapabilities.map(capability => capability.toolName).sort();
const operationLookup = productCapabilities.find(capability => capability.id === 'operations.get');
const operationLookupSchema = readContractSchemas(join(root, 'contracts/schemas')).find(document => document.name === operationLookup.output).schema;
const launcher = process.env.SKYLINESLINK_TEST_LAUNCHER ?? join(root, 'artifacts/dotnet/bin/SkylinesLink.Launcher/debug/SkylinesLink.Launcher.exe');
const setup = process.env.SKYLINESLINK_TEST_SETUP ?? join(root, 'artifacts/dotnet/bin/SkylinesLink.Setup/debug/SkylinesLink.Setup.exe');
const launcherKind = process.env.SKYLINESLINK_TEST_LAUNCHER_KIND ?? 'managed';
assert.ok(['managed', 'nativeaot'].includes(launcherKind));
const processProbe = join(root, 'artifacts/dotnet/bin/SkylinesLink.ProcessProbe/debug/SkylinesLink.ProcessProbe.exe');
const runtimeProbe = process.env.SKYLINESLINK_TEST_RUNTIME_PROBE ??
  join(root, 'artifacts/dotnet/bin/SkylinesLink.RuntimeProbe/debug/SkylinesLink.RuntimeProbe.exe');
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
// Fail before creating a fixture if the selected distribution input is wrong.
// The test driver can use any supported Node patch; copied payloads stay exact.
const runtimeNodePath = nodeRuntimeExecutable();
const runtimeNode = await verifyNodeRuntime(runtimeNodePath);
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
const sdk = createRequire(join(root, 'src/host/package.json'));
const { Client, StreamableHTTPClientTransport } = sdk('@modelcontextprotocol/client');
const { StdioClientTransport } = sdk('@modelcontextprotocol/client/stdio');
const { ReadBuffer, serializeMessage } = sdk('@modelcontextprotocol/server');

async function fixture(productionHost = false, environment = `probe-${randomBytes(12).toString('hex')}`) {
  const directory = join(process.env.USERPROFILE, '.skylineslink', 'environments', environment);
  const core = join(directory, 'releases', '0.0.1');
  await mkdir(join(core, 'runtime'), { recursive: true });
  await mkdir(join(core, 'host'), { recursive: true });
  await writeFile(join(directory, '.owned-probe'), environment);
  await copyFile(runtimeNodePath, join(core, 'runtime/node.exe'));
  const runtime = await verifyNodeRuntime(join(core, 'runtime/node.exe'));
  await copyFile(runtime.license.sourcePath, join(core, runtime.license.relativePath));
  const hostPath = 'host/host.cjs';
  const paths = ['runtime/node.exe', runtime.license.relativePath, hostPath];
  await mkdir(join(core, 'desktop/launcher'), { recursive: true });
  const launcherFiles = launcherKind === 'nativeaot'
    ? ['SkylinesLink.Launcher.exe']
    : ['SkylinesLink.Launcher.exe', 'SkylinesLink.Launcher.dll', 'SkylinesLink.Deployment.dll', 'SkylinesLink.Launcher.deps.json', 'SkylinesLink.Launcher.runtimeconfig.json'];
  for (const file of launcherFiles) {
    const path = `desktop/launcher/${file}`;
    await copyFile(join(dirname(launcher), file), join(core, path));
    paths.push(path);
  }
  if (productionHost) {
    await copyFile(join(root, 'artifacts', hostPath), join(core, hostPath));
    await copyFile(join(root, 'artifacts', hostPath + '.LEGAL.txt'), join(core, hostPath + '.LEGAL.txt'));
    await copyFile(join(root, 'artifacts/host/host.THIRD_PARTY_NOTICES.txt'), join(core, 'host/host.THIRD_PARTY_NOTICES.txt'));
    paths.push(hostPath + '.LEGAL.txt', 'host/host.THIRD_PARTY_NOTICES.txt');
  } else await copyFile(join(import.meta.dirname, 'fixture-host.cjs'), join(core, hostPath));
  const files = [];
  for (const path of paths) {
    const bytes = await readFile(join(core, path));
    files.push({ path, size: bytes.length, sha256: hash(bytes) });
  }
  const manifest = Buffer.from(JSON.stringify({ productId: 'skylineslink', version: '0.0.1', sourceCommit: 'synthetic-probe', contractVersion: '2', files }));
  await writeFile(join(core, 'core-manifest.json'), manifest);
  await writeFile(join(directory, 'activation.json'), JSON.stringify({ productId: 'skylineslink', version: '0.0.1', coreManifestSha256: hash(manifest) }));
  return { environment, directory, core, files, hostPath, manifestSha256: hash(manifest) };
}

function cleanup(fixture) {
  execFileSync('pwsh', ['-NoProfile', '-NonInteractive', '-File', join(import.meta.dirname, 'remove-owned-probe.ps1'), '-ProbeRoot', fixture.directory], { windowsHide: true, stdio: 'pipe' });
}

test('CLI 安装诊断直接核活动 Core，恢复提示不泄露私有内容', async () => {
  const f = await fixture();
  const profile = 'PrivateProfile.Fixture';
  const sentinel = 'PrivateFixtureContent';
  const inspect = (exitCode, ...args) => {
    const result = spawnSync(launcher, ['--cli', '--profile', profile, '--environment', f.environment, 'doctor', ...args], {
      encoding: 'utf8', windowsHide: true, timeout: 10000,
    });
    assert.ifError(result.error);
    assert.equal(result.status, exitCode);
    assert.equal(result.stderr, '');
    for (const privateValue of [f.environment, f.directory, profile, sentinel])
      assert.equal(result.stdout.includes(privateValue), false);
    return JSON.parse(result.stdout);
  };
  try {
    const connection = join(f.directory, 'connection');
    await mkdir(connection);
    await writeFile(join(connection, 'authorization.json'), sentinel);
    const verified = inspect(0);
    assert.deepEqual(verified, { ok: true, result: {
      status: 'hostRuntimeVerified', version: '0.0.1', coreManifestSha256: f.manifestSha256,
    } });
    assert.equal(inspect(2, 'unexpected').error.code, 'INVALID_ARGUMENTS');
    const marker = join(f.directory, 'local-update.txt');
    await writeFile(marker, sentinel);
    assert.deepEqual(inspect(1), { ok: false, error: {
      code: 'UPDATE_INCOMPLETE', stage: 'update', recovery: 'Resume Setup from the original installer.',
    } });
    assert.equal(await readFile(marker, 'utf8'), sentinel);
    await unlink(marker);
    await rename(join(f.core, f.hostPath), join(f.core, f.hostPath + '.held'));
    const missing = inspect(1).error;
    assert.equal(missing.stage, 'hostRuntime');
    assert.equal(missing.code, 'FILE_MISSING');
    await writeFile(join(f.directory, 'activation.json'), JSON.stringify({ productId: sentinel }));
    const invalid = inspect(1).error;
    assert.equal(invalid.stage, 'activation');
    assert.equal(invalid.code, 'INVALID_CORE');
    assert.equal(await readFile(join(connection, 'authorization.json'), 'utf8'), sentinel);
  } finally { cleanup(f); }
});

test('CLI 通过固定启动器发现同一工具、读取契约并调用真实 Host', async () => {
  const f = await fixture(true);
  try {
    const invokeWithInput = (exitCode, input, ...args) => {
      const result = spawnSync(launcher, ['--cli', '--environment', f.environment, ...args], {
        cwd: f.directory, encoding: 'utf8', input, windowsHide: true, timeout: 18000,
      });
      assert.ifError(result.error);
      assert.equal(result.status, exitCode, `${result.stdout}\n${result.stderr}`);
      return JSON.parse(result.stdout);
    };
    const invoke = (exitCode, ...args) => invokeWithInput(exitCode, undefined, ...args);

    const nodeNotice = join(f.core, 'runtime/Node.LICENSE.txt');
    await rename(nodeNotice, `${nodeNotice}.held`);
    const help = invoke(0, 'help');
    assert.throws(() => execFileSync(setup, ['verify-core', f.core], { windowsHide: true, stdio: 'pipe' }));
    await rename(`${nodeNotice}.held`, nodeNotice);
    assert.deepEqual(help.defaults, { profile: 'local', environment: 'default' });
    assert.ok(help.commands.doctor);
    assert.ok(help.commands['connection-status']);
    assert.ok(help.commands['authorize-local-read']);
    assert.ok(help.commands['authorize-local-control']);
    assert.ok(help.commands['set-local-access read|control|revoke']);
    assert.ok(help.commands.reconnect);
    assert.ok(help.commands['call TOOL [--json OBJECT | --json-file PATH | --json-stdin]']);
    const tools = invoke(0, 'tools').tools;
    assert.deepEqual(tools.map(tool => tool.name).sort(), productToolNames);
    assert.ok(help.commands['tools [--match TEXT] [--effect read|write]']);
    assert.deepEqual(invoke(0, 'tools', '--effect', 'write', '--match', 'TRANSPORT.LINE').tools,
      tools.filter(tool => tool.effect === 'write' && tool.id.includes('transport.line')));
    assert.ok(invoke(0, 'tools', '--match', '删线').tools.some(tool => tool.id === 'operations.get'));
    const buses = invoke(0, 'tools', '--effect', 'read', '--match', '公交').tools;
    assert.ok(buses.some(tool => tool.id === 'transport.line.vehicles.get'));
    assert.ok(buses.every(tool => tool.effect === 'read'));
    assert.deepEqual(invoke(0, 'tools', '--match', 'no-such-tool-376a').tools, []);
    assert.equal(invoke(2, 'tools', '--effect', 'write', '--effect', 'read').error.code, 'CLI_USAGE');
    assert.equal(invoke(2, 'tools', '--match').error.code, 'CLI_USAGE');

    const buildingDefinition = invoke(0, 'describe', 'buildings.placement.definition.get');
    assert.equal(buildingDefinition.effect, 'read');
    assert.equal(buildingDefinition.revision, '5');
    assert.equal(buildingDefinition.inputSchema.properties.includeRootValidation.type, 'boolean');
    assert.ok(buildingDefinition.outputSchema.oneOf[0].properties.rootValidation);
    assert.equal(buildingDefinition.inputSchema.properties.includeAreaValidation.type, 'boolean');
    assert.ok(buildingDefinition.outputSchema.oneOf[0].properties.areaValidation);
    assert.equal(buildingDefinition.inputSchema.properties.includeNetworkValidation.type, 'boolean');
    assert.ok(buildingDefinition.outputSchema.oneOf[0].properties.networkValidation);
    assert.equal(buildingDefinition.inputSchema.properties.dryRun, undefined);
    const relocationDefinition = invoke(0, 'describe', 'skylines_building_relocation_definition_get');
    assert.equal(relocationDefinition.effect, 'read');
    assert.equal(relocationDefinition.revision, '2');
    assert.deepEqual(relocationDefinition.inputSchema.required, ['scope', 'building', 'pose']);
    assert.equal(relocationDefinition.inputSchema.properties.includeRootValidation.type, 'boolean');
    assert.ok(relocationDefinition.outputSchema.oneOf[0].properties.rootValidation);
    const upgradeDefinition = invoke(0, 'describe', 'buildings.upgrades.definition.get');
    assert.equal(upgradeDefinition.revision, '13');
    assert.equal(upgradeDefinition.inputSchema.properties.includeNetworkValidation.type, 'boolean');
    assert.equal(upgradeDefinition.outputSchema.$id, 'urn:skylineslink:contract:building-upgrade-definition-result:13');
    assert.ok(upgradeDefinition.outputSchema.oneOf[0].properties.objectApplication.enum.includes('prepared'));

    const buildingBuild = invoke(0, 'describe', 'buildings.build');
    assert.deepEqual(buildingBuild, invoke(0, 'describe', 'skylines_building_build'));
    assert.equal(buildingBuild.effect, 'write');
    assert.deepEqual(buildingBuild.inputSchema.$defs.BuildingBuildQuote.required, ['position', 'rotation', 'cost']);
    assert.equal(invoke(2, 'call', 'buildings.build', '--json', '{}').error.code, 'INVALID_ARGUMENTS');
    const relocation = invoke(0, 'describe', 'buildings.relocate');
    assert.deepEqual(relocation, invoke(0, 'describe', 'skylines_building_relocate'));
    assert.equal(relocation.effect, 'write');
    assert.ok(relocation.inputSchema.$defs.BuildingBuildCommand.required.includes('relocation'));
    assert.equal(buildingBuild.inputSchema.$defs.BuildingBuildCommand.properties.relocation, undefined);
    assert.equal(invoke(2, 'call', 'buildings.relocate', '--json', '{}').error.code, 'INVALID_ARGUMENTS');

    const description = invoke(0, 'describe', 'saves.reopen');
    assert.deepEqual(description, invoke(0, 'describe', 'skylines_save_reopen'));
    assert.equal(description.revision, '5');
    assert.equal(description.effect, 'write');
    assert.ok(description.inputSchema.properties.cloudCandidateVersion);
    assert.ok(description.inputSchema.properties.referenceCandidateVersion);
    assert.ok(description.outputSchema.properties);
    const saves = invoke(0, 'describe', 'saves.list');
    assert.equal(saves.outputSchema.$id, 'urn:skylineslink:contract:save-list-result:4');
    const referenceKey = { writeContextId: 'fixture', requestId: 'reference-save' };
    const reference = invoke(1, 'call', 'saves.reopen', '--json', JSON.stringify({ submissionKey: referenceKey,
      metadataAssetId: 'a'.repeat(32), referenceCandidateVersion: 'd'.repeat(64), fingerprint: null }));
    assert.equal(reference.result.error.code, 'GAME_UNAVAILABLE');
    assert.deepEqual(reference.result.error.selector, { kind: 'submissionKey', submissionKey: referenceKey });

    const paint = invoke(0, 'describe', 'zoning.paint');
    assert.equal(paint.effect, 'write');
    assert.deepEqual(paint.inputSchema.required, ['selection', 'candidateVersion', 'submissionKey']);
    const submissionKey = { writeContextId: 'fixture', requestId: 'clear-zoning' };
    const selection = { scope: { instanceId: 'fixture', generation: '1' }, target: null,
      points: [{ x: 0, z: 0 }, { x: 24.125, z: 0 }, { x: 24.125, z: 16 }] };
    const disconnected = invoke(1, 'call', 'zoning.paint', '--json', JSON.stringify({ selection, candidateVersion: 'a'.repeat(64), submissionKey }));
    assert.equal(disconnected.result.error.code, 'GAME_UNAVAILABLE');
    assert.deepEqual(disconnected.result.error.selector, { kind: 'submissionKey', submissionKey });

    const lotRead = invoke(0, 'describe', 'zoning.lots.get');
    assert.equal(lotRead.effect, 'read');
    assert.equal(lotRead.inputSchema.properties.blocks.maxItems, 8);
    assert.equal(lotRead.outputSchema.$id, 'urn:skylineslink:contract:zone-lots-result:1');
    const road = invoke(0, 'describe', 'network.road.definition.get');
    assert.equal(road.effect, 'read');
    assert.equal(road.revision, '17');
    assert.equal(road.outputSchema.$id, 'urn:skylineslink:contract:road-definition-result:17');
    assert.equal(road.inputSchema.properties.includeCandidateVersion.type, 'boolean');
    assert.deepEqual(road.inputSchema.required, ['scope', 'asset', 'start', 'end']);
    assert.equal(road.inputSchema.properties.includeNodes.type, 'boolean');
    assert.equal(road.inputSchema.properties.includeEdges.type, 'boolean');
    assert.equal(road.inputSchema.properties.includeComposition.type, 'boolean');
    assert.equal(road.inputSchema.properties.includeGeometry.type, 'boolean');
    assert.equal(road.inputSchema.properties.includeCost.type, 'boolean');
    assert.equal(road.inputSchema.properties.includeEdgeValidation.type, 'boolean');
    assert.equal(road.inputSchema.properties.includeLanes.type, 'boolean');
    const roadOffline = invoke(1, 'call', 'skylines_road_definition_get', '--json', JSON.stringify({
      scope: selection.scope, asset: { index: 44, version: 1, nativeId: 'RoadPrefab/TwoLane' },
      start: { kind: 'ground', x: 4.1, z: 18 }, end: { kind: 'ground', x: 72, z: 18 },
    }));
    assert.equal(roadOffline.result.error.code, 'GAME_UNAVAILABLE');
    const snappedOffline = invoke(1, 'call', 'skylines_road_definition_get', '--json', JSON.stringify({
      scope: selection.scope, asset: { index: 44, version: 1, nativeId: 'RoadPrefab/TwoLane' },
      start: { kind: 'node', index: 53, version: 4 }, end: { kind: 'edge', index: 87, version: 2, curvePosition: 0.42 },
      tangentIntersection: { x: 28, z: 44 }, includeNodes: true,
    }));
    assert.equal(snappedOffline.result.error.code, 'GAME_UNAVAILABLE');
    const splitOffline = invoke(1, 'call', 'network.road.definition.get', '--json', JSON.stringify({
      scope: selection.scope, asset: { index: 44, version: 1, nativeId: 'RoadPrefab/TwoLane' },
      start: { kind: 'ground', x: 4.1, z: 18, elevationOffset: 12 }, end: { kind: 'ground', x: 234, z: 18 },
      includeEdgeValidation: true, includeCost: true, includeLanes: true,
    }));
    assert.equal(splitOffline.result.error.code, 'GAME_UNAVAILABLE');
    const build = invoke(0, 'describe', 'network.road.build');
    assert.equal(build.effect, 'write');
    assert.deepEqual(build.inputSchema.required, ['candidate', 'candidateVersion', 'submissionKey']);
    const roadKey = { ...submissionKey, requestId: 'road-build' };
    const buildOffline = invoke(1, 'call', 'network.road.build', '--json', JSON.stringify({
      candidate: { scope: selection.scope, asset: { index: 44, version: 1, nativeId: 'RoadPrefab/TwoLane' },
        start: { kind: 'ground', x: 4.1, z: 18 }, end: { kind: 'ground', x: 72, z: 18 } },
      candidateVersion: 'a'.repeat(64), submissionKey: roadKey,
    }));
    assert.equal(buildOffline.result.error.code, 'GAME_UNAVAILABLE');
    assert.deepEqual(buildOffline.result.error.selector, { kind: 'submissionKey', submissionKey: roadKey });
    const zoningQuote = invoke(0, 'describe', 'network.road.zoning.preflight');
    assert.equal(zoningQuote.revision, '4');
    assert.deepEqual(zoningQuote.outputSchema.oneOf[0].properties.netAmount.type, ['integer', 'null']);
    const zoning = invoke(0, 'describe', 'network.road.zoning.set');
    assert.equal(zoning.effect, 'write');
    assert.equal(zoning.revision, '2');
    assert.ok(zoning.inputSchema.required.includes('expectedNetAmount'));
    assert.deepEqual(zoning.inputSchema.properties.candidate.properties.enabledSides.enum, ['both', 'left', 'right', 'neither']);
    const zoningKey = { ...submissionKey, requestId: 'road-zoning' };
    const zoningOffline = invoke(1, 'call', 'network.road.zoning.set', '--json', JSON.stringify({
      candidate: { scope: selection.scope, edge: { index: 87, version: 2 }, enabledSides: 'left' },
      candidateVersion: 'a'.repeat(64), expectedNetAmount: -75, submissionKey: zoningKey,
    }));
    assert.equal(zoningOffline.result.error.code, 'GAME_UNAVAILABLE');
    assert.deepEqual(zoningOffline.result.error.selector, { kind: 'submissionKey', submissionKey: zoningKey });
    const progress = invoke(0, 'describe', 'simulation.progress.get');
    assert.equal(progress.revision, '3');
    assert.equal(progress.outputSchema.$id, 'urn:skylineslink:contract:simulation-progress:3');
    assert.deepEqual(progress.outputSchema.oneOf[0].properties.renderedFrames.type, ['integer', 'null']);
    assert.deepEqual(progress.outputSchema.oneOf[0].properties.processCpuMicroseconds.type, ['integer', 'null']);
    const networkAsset = invoke(0, 'describe', 'skylines_network_asset_get');
    assert.equal(networkAsset.effect, 'read');
    assert.deepEqual(networkAsset.inputSchema.required, ['scope', 'asset']);
    const networkAssetOffline = invoke(1, 'call', 'network.asset.get', '--json', JSON.stringify({
      scope: selection.scope, asset: { index: 44, version: 1, nativeId: 'RoadPrefab/TwoLane' },
    }));
    assert.equal(networkAssetOffline.result.error.code, 'GAME_UNAVAILABLE');
    const edgeSearch = invoke(0, 'describe', 'network.edges.search');
    assert.deepEqual(edgeSearch.inputSchema.required, ['scope', 'bounds']);
    const edgeSearchOffline = invoke(1, 'call', 'skylines_network_edges_search', '--json', JSON.stringify({
      scope: selection.scope, bounds: { min: { x: 4, y: 12, z: 18 }, max: { x: 72, y: 14, z: 36 } },
    }));
    assert.equal(edgeSearchOffline.result.error.code, 'GAME_UNAVAILABLE');
    const lotAssets = invoke(0, 'describe', 'zoning.lot.assets.list');
    assert.equal(lotAssets.effect, 'read');
    assert.deepEqual(lotAssets.inputSchema.required, ['scope', 'block', 'lot', 'page']);
    assert.equal(lotAssets.outputSchema.$id, 'urn:skylineslink:contract:zone-lot-assets-result:1');
    const demand = invoke(0, 'describe', 'city.demand.get');
    assert.equal(demand.effect, 'read');
    assert.deepEqual(demand.inputSchema.required, ['scope']);
    assert.equal(demand.outputSchema.$id, 'urn:skylineslink:contract:city-demand-result:1');
    const lotBuildings = invoke(0, 'describe', 'zoning.lot.buildings.get');
    assert.equal(lotBuildings.effect, 'read');
    assert.deepEqual(lotBuildings.inputSchema.required, ['scope', 'block', 'lot', 'corners']);
    assert.equal(lotBuildings.outputSchema.$id, 'urn:skylineslink:contract:zone-lot-buildings-result:1');
    const infrastructure = invoke(0, 'describe', 'buildings.infrastructure.get');
    assert.equal(infrastructure.effect, 'read');
    assert.deepEqual(infrastructure.inputSchema.required, ['scope', 'building']);
    assert.equal(infrastructure.outputSchema.$id, 'urn:skylineslink:contract:building-infrastructure-result:1');
    const workplaces = invoke(0, 'describe', 'workplaces.get');
    assert.equal(workplaces.effect, 'read');
    assert.deepEqual(workplaces.inputSchema.required, ['scope', 'building', 'employer', 'offset']);
    const workplace = invoke(1, 'call', 'workplaces.get', '--json', JSON.stringify({
      scope: selection.scope, building: { index: 71, version: 4 }, employer: null, offset: 0,
    }));
    assert.equal(workplace.result.error.code, 'GAME_UNAVAILABLE');

    const argumentFile = '参数 文件.json';
    await writeFile(join(f.directory, argumentFile), '\uFEFF' + JSON.stringify({ language: 'zh-CN' }));
    const guidance = invoke(0, 'call', 'skylines_guidance_search', '--json-file', argumentFile);
    assert.equal(guidance.ok, true);
    assert.equal(guidance.tool, 'skylines_guidance_search');
    assert.equal(guidance.result.language, 'zh-CN');
    assert.equal(invoke(2, 'call', 'skylines_context', '--json-file', '缺失文件.json').error.code, 'INVALID_ARGUMENT_FILE');
    assert.equal(invoke(2, 'call', 'skylines_context', '--json-file', '.').error.code, 'INVALID_ARGUMENT_FILE');
    await writeFile(join(f.directory, argumentFile), Buffer.alloc(64 * 1024 + 1, 32));
    assert.equal(invoke(2, 'call', 'skylines_context', '--json-file', argumentFile).error.code, 'INVALID_ARGUMENT_FILE');
    await writeFile(join(f.directory, argumentFile), '{');
    assert.equal(invoke(2, 'call', 'skylines_context', '--json-file', argumentFile).error.code, 'INVALID_JSON');
    const stdinCall = ['call', 'skylines_guidance_search', '--json-stdin'];
    const stdinJson = Buffer.from('\uFEFF' + JSON.stringify({ language: 'zh-CN', query: '继续存档' }) + '\r\n');
    const stdinAtLimit = Buffer.alloc(64 * 1024, 32);
    stdinJson.copy(stdinAtLimit);
    const stdinGuidance = invokeWithInput(0, stdinAtLimit, ...stdinCall).result;
    assert.equal(stdinGuidance.language, 'zh-CN');
    assert.equal(stdinGuidance.query, '继续存档');
    assert.equal(invokeWithInput(2, Buffer.concat([stdinAtLimit, Buffer.from(' ')]), ...stdinCall).error.code, 'INVALID_ARGUMENT_STDIN');
    assert.equal(invokeWithInput(2, '', ...stdinCall).error.code, 'INVALID_ARGUMENT_STDIN');
    assert.equal(invokeWithInput(2, Buffer.from([0xff]), ...stdinCall).error.code, 'INVALID_JSON');
    assert.equal(invokeWithInput(2, '{}{}', ...stdinCall).error.code, 'INVALID_JSON');
    assert.equal(invokeWithInput(2, '{"extra":true}', ...stdinCall).error.code, 'INVALID_ARGUMENTS');
    assert.equal(invoke(2, ...stdinCall, '--json', '{}').error.code, 'CLI_USAGE');
    assert.equal(invoke(1, 'call', 'skylines_context').result.error.code, 'GAME_UNAVAILABLE');
    assert.equal(invoke(2, 'call', 'skylines_context', '--json', '{').error.code, 'INVALID_JSON');
    assert.equal(invoke(2, 'call', 'skylines_context', '--json', '{"extra":true}').error.code, 'INVALID_ARGUMENTS');
    assert.equal(invoke(2, 'call', 'unknown.tool').error.code, 'UNKNOWN_TOOL');
  } finally { cleanup(f); }
});

test('CLI 只为启动和原请求回查分配启动管道', async () => {
  const f = await fixture();
  try {
    const invoke = tool => JSON.parse(execFileSync(launcher,
      ['--cli', '--profile', 'Probe.GameLaunch', '--environment', f.environment, 'call', tool],
      { encoding: 'utf8', windowsHide: true, timeout: 10000, env: { ...process.env, SKYLINESLINK_LAUNCH_PIPE: '' } }));
    for (const tool of ['game.launch', 'skylines_game_launch', 'game.launch.get', 'skylines_game_launch_get'])
      assert.deepEqual(invoke(tool), { launchBridge: true });
    assert.deepEqual(invoke('system.context'), { launchBridge: false });
  } finally { cleanup(f); }
});

test('CLI 返回有界结果，stdout 停读后按期退出', async () => {
  const f = await fixture();
  const children = [];
  try {
    const args = ['--cli', '--environment', f.environment, 'large-result'];
    const result = JSON.parse(execFileSync(launcher, args, { encoding: 'utf8', windowsHide: true, timeout: 10000 }));
    assert.equal(result.value.length, 192 * 1024);
    for (const mode of ['pipe', 'overlapped']) {
      const child = spawn(launcher, args, { windowsHide: true, stdio: ['ignore', mode, 'ignore'] });
      const exited = once(child, 'exit');
      children.push({ child, exited });
      assert.deepEqual(await within(exited, 8000), [74, null]);
    }
  } finally {
    for (const { child, exited } of children) {
      try {
        if (child.exitCode === null && child.signalCode === null) { child.kill(); await within(exited); }
      } finally { child.stdout.destroy(); }
    }
    cleanup(f);
  }
});

test('静默窗口：冷启动尺寸、隐藏、进程身份和同窗交还', () => {
  const result = JSON.parse(execFileSync(processProbe, ['hidden-game-window'], {
    encoding: 'utf8', windowsHide: true, timeout: 20000,
  }));
  assert.deepEqual(result, { started: true, initialSize: true, exactWindowCloaked: true, dpiUnchanged: true, releasedSameWindow: true, exitCode: 0 });
});

test('静默窗口：不同 DPI 时仍使用原顶层窗口', () => {
  const result = JSON.parse(execFileSync(processProbe, ['hidden-game-different-dpi'], {
    encoding: 'utf8', windowsHide: true, timeout: 20000,
  }));
  assert.deepEqual(result, { started: true, initialSize: true, exactWindowCloaked: true, dpiUnchanged: true, releasedSameWindow: true, exitCode: 0 });
});

test('静默窗口：启动前订阅，窗口交接期间的短暂露窗也阻止确认', () => {
  const result = JSON.parse(execFileSync(processProbe, ['hidden-game-startup-visibility'], {
    encoding: 'utf8', windowsHide: true, timeout: 35000,
  }));
  assert.deepEqual(result, { visibleUnityRejectedBeforeGraphics: true, visibleAuxiliaryRejected: true,
    transientUnityShowObserved: true, destroyedWindowRejectedAsUnresolved: true,
    childControlDoesNotReject: true, attachedAuxiliaryWindowObserved: true,
    auxiliaryDuringAttachmentRejected: true, mainWindowDuringAttachmentRejected: true,
    queuedMessagesDeferAttachment: true, attachmentConfirmedAfterQueueDrains: true,
    resizeDuringAttachmentKeptSameWindow: true,
    failedObserverCanceledBeforeExecution: true, fatalDialogClosed: true, unrelatedDialogRetained: true });
});

test('静默窗口：Host Job 和 Launcher 退出后，同一窗口留存并交还', () => {
  const result = JSON.parse(execFileSync(processProbe, ['hidden-game-job-boundary'], {
    encoding: 'utf8', windowsHide: true, timeout: 25000,
  }));
  assert.deepEqual(result, { hostJobClosed: true, launcherExited: true, windowSurvived: true, sameGameExited: true });
});

test('静默启动授权：核对现有 Control 授权，持久消耗请求并记录实际进程', async () => {
  const environment = `probe-${randomBytes(12).toString('hex')}`;
  const options = { encoding: 'utf8', windowsHide: true, timeout: 20000 };
  await mkdir(join(process.env.USERPROFILE, '.skylineslink', 'environments'), { recursive: true });
  const f = JSON.parse(execFileSync(processProbe, ['history-fixture', environment], options));
  try {
    const version = '0.0.1';
    const productId = 'skylineslink';
    const core = join(f.directory, 'releases', version);
    const payload = Buffer.from('fixture');
    const manifest = Buffer.from(JSON.stringify({
      productId, version, sourceCommit: 'synthetic-probe', contractVersion: '2',
      files: [{ path: 'host/host.cjs', size: payload.length, sha256: hash(payload) }],
    }));
    await mkdir(join(core, 'host'), { recursive: true });
    await writeFile(join(core, 'host', 'host.cjs'), payload);
    await writeFile(join(core, 'core-manifest.json'), manifest);
    await writeFile(join(f.directory, 'activation.json'), JSON.stringify({ productId, version, coreManifestSha256: hash(manifest) }));
    const result = JSON.parse(execFileSync(processProbe, ['game-launch-authority-fixture', environment], options));
    assert.equal(result.checks, 29);
  } finally { cleanup(f); }
});

test('安装目标：原生位置、完整游戏身份、歧义与手选重核', async () => {
  const options = { encoding: 'utf8', windowsHide: true };
  const environment = `probe-${randomBytes(12).toString('hex')}`;
  const f = JSON.parse(execFileSync(processProbe, ['history-root', environment], options));
  const game = join(f.directory, '游戏 程序');
  const gameData = join(game, 'Cities2_Data');
  const user = join(f.directory, '用户 数据');
  const redirected = join(f.directory, '其他 数据');
  const unknown = join(f.directory, '未知 数据');
  const alternateGame = join(f.directory, '另一份游戏');
  const locate = data => JSON.parse(execFileSync(setup, ['locate-game', game, data], options));
  const launchTarget = (probe, data, ...registered) =>
    JSON.parse(execFileSync(processProbe, [probe, data, ...registered], options));
  const launch = (data, ...registered) => launchTarget('steam-game-launch-target', data, ...registered);
  const ordinaryLaunch = (data, ...registered) => launchTarget('steam-game-ordinary-launch-target', data, ...registered);
  const observed = data => `[2026-01-01 00:00:00,000] [INFO]  Storage info:\n  User data path: ${data.replaceAll('\\', '/')}\n  Game data path: ${gameData.replaceAll('\\', '/')}\n`;
  try {
    await mkdir(join(gameData, 'Managed'), { recursive: true });
    await writeFile(join(game, 'Cities2.exe'), '');
    await writeFile(join(gameData, 'Managed', 'Game.dll'), '');
    await writeFile(join(gameData, 'app.info'), 'Colossal Order\nCities Skylines II');
    await mkdir(join(redirected, 'Logs'), { recursive: true });
    await writeFile(join(redirected, 'Logs', 'FileSystem.log'), observed(redirected));
    await mkdir(join(unknown, 'Logs'), { recursive: true });
    await writeFile(join(unknown, 'Logs', 'FileSystem.log'), observed(redirected));

    assert.deepEqual(locate(redirected), { status: 'found', targets: [{ gameDirectory: game,
      userDataDirectory: redirected, modsDirectory: join(redirected, 'Mods') }] });
    assert.deepEqual(locate(unknown), { status: 'not-found', targets: [] });
    const candidates = JSON.parse(execFileSync(processProbe, ['game-install-targets', user, redirected, game,
      game + '\\', unknown], options));
    assert.deepEqual(candidates, [{ GameDirectory: game, UserDataDirectory: user },
      { GameDirectory: game, UserDataDirectory: redirected }]);
    assert.deepEqual(launch(redirected, game, game + '\\'), { GameDirectory: game, UserDataDirectory: redirected });
    assert.equal(launch(user, game), null);
    assert.deepEqual(ordinaryLaunch(user, game, game + '\\'), { GameDirectory: game, UserDataDirectory: user });
    assert.equal(launch(unknown, game), null);
    assert.equal(ordinaryLaunch(unknown, game), null);
    assert.equal(launch(redirected, unknown), null);

    const alternateData = join(alternateGame, 'Cities2_Data');
    await mkdir(join(alternateData, 'Managed'), { recursive: true });
    await writeFile(join(alternateGame, 'Cities2.exe'), '');
    await writeFile(join(alternateData, 'Managed', 'Game.dll'), '');
    await writeFile(join(alternateData, 'app.info'), 'Colossal Order\nCities Skylines II');
    assert.equal(ordinaryLaunch(user, game, alternateGame), null);
    assert.deepEqual(ordinaryLaunch(redirected, alternateGame, game), { GameDirectory: game, UserDataDirectory: redirected });
    await assert.rejects(readdir(join(redirected, 'Mods')), { code: 'ENOENT' });

    await writeFile(join(gameData, 'app.info'), 'Colossal Order\nCities Skylines');
    assert.deepEqual(locate(redirected), { status: 'not-found', targets: [] });
    assert.equal(launch(redirected, game), null);
  } finally { cleanup(f); }
});

test('静默启动环境：实际子进程接收隔离的 Steam 和 Windows 环境', () => {
  const result = JSON.parse(execFileSync(processProbe, ['steam-game-environment'], {
    encoding: 'utf8', windowsHide: true, timeout: 12000,
  }));
  assert.deepEqual(result, { verified: true });
});

test('安装 CLI：无有效目标和缺少原包均返回机器可读失败', async () => {
  const directory = await mkdtemp(join(tmpdir(), 'skylineslink-setup-cli-'));
  const game = join(directory, '游戏 程序');
  const gameData = join(game, 'Cities2_Data');
  const managed = join(gameData, 'Managed');
  const userData = join(directory, '用户 数据');
  const logs = join(userData, 'Logs');
  const source = join(directory, 'missing-core');
  const files = [
    [join(game, 'Cities2.exe'), ''],
    [join(managed, 'Game.dll'), ''],
    [join(gameData, 'app.info'), 'Colossal Order\nCities Skylines II'],
    [join(logs, 'FileSystem.log'), `[2026-01-01 00:00:00,000] [INFO]  Storage info:\n  User data path: ${userData}\n  Game data path: ${gameData}\n`],
  ];
  const invoke = (exitCode, ...args) => {
    const result = spawnSync(setup, args, { encoding: 'utf8', windowsHide: true, timeout: 8000 });
    assert.ifError(result.error);
    assert.equal(result.status, exitCode, result.stderr);
    return JSON.parse(result.stdout);
  };
  try {
    assert.deepEqual(invoke(1, 'install-game', source, game, userData), { status: 'not-found', targets: [] });
    assert.deepEqual(invoke(1, 'uninstall-local-mod', game, userData), { status: 'not-found', targets: [] });
    await mkdir(managed, { recursive: true });
    await mkdir(logs, { recursive: true });
    for (const [file, contents] of files) await writeFile(file, contents);

    const canonicalGame = await realpath(game);
    const canonicalData = await realpath(userData);
    assert.deepEqual(invoke(0, 'locate-game', game, userData),
      { status: 'found', targets: [{ gameDirectory: canonicalGame, userDataDirectory: canonicalData, modsDirectory: join(canonicalData, 'Mods') }] });
    const { systemCode, ...result } = invoke(1, 'install-game', source, game, userData);
    assert.match(systemCode, /^[0-9A-F]{8}$/);
    assert.deepEqual(result, { status: 'failed', code: 'GAME_SETUP_FAILED', step: 'verify-source',
      launcherPublicationAttempted: false, activationPublicationAttempted: false, modPublicationAttempted: false });
    await assert.rejects(readdir(join(userData, 'Mods')), { code: 'ENOENT' });
  } finally {
    const ignoreMissing = error => { if (error.code !== 'ENOENT') throw error; };
    for (const [file] of files) await unlink(file).catch(ignoreMissing);
    for (const path of [managed, gameData, game, logs, userData, directory]) await rmdir(path).catch(ignoreMissing);
  }
});

test('静默启动并发：不同工作进程在同一会话互斥，释放后可申请', () => {
  execFileSync(processProbe, ['steam-game-creation-slot'], { windowsHide: true, timeout: 12000 });
});

async function within(promise, milliseconds = 8000, stage = '离线端到端探针') {
  let timer;
  const timeout = new Error(`${stage}超过 ${milliseconds} ms`);
  try {
    return await Promise.race([promise, new Promise((_, reject) => {
      timer = setTimeout(() => reject(timeout), milliseconds);
    })]);
  }
  finally { clearTimeout(timer); }
}

function start(fixture, { profile = 'Probe.With_Id', drainOutput = true, pipeMode = 'pipe', relayReport = false, entryPath = launcher } = {}) {
  const reportPath = join(fixture.directory, 'relay-report.json');
  const command = relayReport ? processProbe : entryPath;
  const args = relayReport ? ['relay-run', join(fixture.core, 'runtime/node.exe'), join(fixture.core, fixture.hostPath), fixture.core,
    profile, fixture.environment, fixture.manifestSha256, reportPath]
    : ['--profile', profile, '--environment', fixture.environment.toUpperCase()];
  const child = spawn(command, args, { windowsHide: true, stdio: [pipeMode, pipeMode, 'pipe'] });
  const output = [];
  if (drainOutput) child.stdout.on('data', chunk => output.push(chunk));
  else child.stdout.pause();
  const diagnostics = [];
  child.stderr.on('data', chunk => diagnostics.push(chunk));
  const exit = once(child, drainOutput ? 'close' : 'exit');
  const ready = (async () => {
    const deadline = performance.now() + 8000;
    while (performance.now() < deadline) {
      try { return JSON.parse(await readFile(join(fixture.directory, 'fixture-ready.json'), 'utf8')); }
      catch (error) { if (error.code !== 'ENOENT') throw error; }
      if (child.exitCode !== null || child.signalCode !== null) throw new Error('启动器在子进程就绪前退出');
      await sleep(20);
    }
    throw new Error('启动器未产生子进程就绪证据');
  })();
  void ready.catch(() => {});
  return { child, output, diagnostics, exit, ready, reportPath };
}

async function requireGone(pid) {
  for (let i = 0; i < 50; i++) {
    try { process.kill(pid, 0); } catch (error) { if (error.code === 'ESRCH') return; throw error; }
    await sleep(20);
  }
  assert.fail('本次启动器仍留下自有子进程');
}

function launchFrame(action, requestId, profile, authorityEpoch) {
  const request = Buffer.alloc(81);
  request[0] = action;
  Buffer.from(requestId, 'hex').copy(request, 1);
  Buffer.from(profile.profileInstanceId, 'hex').copy(request, 17);
  request.writeBigInt64LE(BigInt(authorityEpoch), 33);
  request.writeBigInt64LE(BigInt(profile.grantEpoch), 41);
  Buffer.from(profile.internalToken, 'hex').copy(request, 49);
  return request;
}

async function exchangeLaunch(run, request, milliseconds = 6000) {
  const size = run.output.reduce((bytes, chunk) => bytes + chunk.length, 0);
  run.child.stdin.write(request);
  const deadline = performance.now() + milliseconds;
  while (run.output.reduce((bytes, chunk) => bytes + chunk.length, 0) < size + 14 &&
      performance.now() < deadline && run.child.exitCode === null) await sleep(20);
  const response = Buffer.concat(run.output).subarray(size);
  assert.equal(response.length, 14);
  return response;
}

test('静默启动私有通道：只转发自有 Host，并接收独立工作进程的拒绝回执', { timeout: 35000 }, async () => {
  const environment = `probe-${randomBytes(12).toString('hex')}`;
  await mkdir(join(process.env.USERPROFILE, '.skylineslink', 'environments'), { recursive: true });
  const owned = JSON.parse(execFileSync(processProbe, ['history-fixture', environment], { encoding: 'utf8', windowsHide: true }));
  let run, holder;
  try {
    const f = await fixture(false, environment);
    const connection = join(f.directory, 'connection');
    const auth = join(connection, 'authorization.json');
    const authorization = JSON.parse(await readFile(auth, 'utf8'));
    const profile = authorization.profiles[0];
    Object.assign(profile, { profileId: 'Probe.GameLaunch', scopeMask: 4 });
    await writeFile(auth, JSON.stringify(authorization));
    // Prevent native creation even on a machine where local preflight succeeds.
    holder = await boundaryProbe('hold-file', join(connection, 'authority.lock'));
    run = start(f, { profile: profile.profileId });
    const ready = await run.ready;
    assert.match(ready.launchPipe, /skylineslink-launch-host-[a-f0-9]{32}$/);
    assert.ok(ready.args.every(arg => !arg.includes(ready.launchPipe)));
    const requestId = randomBytes(16).toString('hex');
    const request = launchFrame(0x31, requestId, profile, authorization.authorityEpoch);
    const foreign = createConnection(ready.launchPipe);
    try {
      let reached = false;
      let bytes = 0;
      const closed = new Promise((resolve, reject) => {
        foreign.once('connect', () => { reached = true; foreign.write(request); });
        foreign.on('data', chunk => { bytes += chunk.length; });
        foreign.once('error', error => {
          // Windows can report the server's immediate disconnect before Node emits connect.
          if (['ECONNRESET', 'EPIPE'].includes(error.code)) reached = true;
          else reject(error);
        });
        foreign.once('close', resolve);
      });
      await within(closed, 3000);
      assert.ok(reached, 'the same-user attempt reached the native pipe');
      assert.equal(bytes, 0);
    } finally { foreign.destroy(); }

    const refusal = await exchangeLaunch(run, request, 21000);
    assert.ok([1, 8, 9, 10].includes(refusal[0]));
    assert.deepEqual(refusal.subarray(1), Buffer.alloc(13));
    await assert.rejects(readFile(join(f.directory, 'connection',
      'game-launch-' + requestId + '.receipt')), { code: 'ENOENT' });
    run.child.stdin.end();
    assert.deepEqual(await within(run.exit), [23, null]);
    await requireGone(ready.grandchild);
  } finally {
    if (run && run.child.exitCode === null && run.child.signalCode === null) {
      run.child.kill();
      await within(run.exit);
    }
    await holder?.stop();
    cleanup(owned);
  }
});

test('静默启动回查：按原请求区分未确认、原进程存活、退出与授权变化', { timeout: 35000 }, async () => {
  const environment = `probe-${randomBytes(12).toString('hex')}`;
  const options = { encoding: 'utf8', windowsHide: true, timeout: 20000 };
  await mkdir(join(process.env.USERPROFILE, '.skylineslink', 'environments'), { recursive: true });
  const owned = JSON.parse(execFileSync(processProbe, ['history-fixture', environment], options));
  let run;
  try {
    const f = await fixture(false, environment);
    const connection = join(f.directory, 'connection');
    const authorizationPath = join(connection, 'authorization.json');
    const initial = JSON.parse(await readFile(authorizationPath, 'utf8'));
    initial.profiles[0].profileId = 'Probe.GameLaunch';
    await writeFile(authorizationPath, JSON.stringify(initial));
    run = start(f, { profile: 'Probe.GameLaunch' });
    const ready = await run.ready;
    const sample = JSON.parse(execFileSync(processProbe, ['game-launch-authority-fixture', environment, String(ready.grandchild)], options));
    const authorization = JSON.parse(await readFile(authorizationPath, 'utf8'));
    const profile = authorization.profiles[0];
    const lookup = (id, selected = profile, epoch = authorization.authorityEpoch) =>
      exchangeLaunch(run, launchFrame(2, id, selected, epoch));
    const noProcess = code => Buffer.from([code, ...Buffer.alloc(13)]);
    const filename = id => join(connection, 'game-launch-' + id + '.receipt');
    const missing = randomBytes(16).toString('hex');
    assert.deepEqual(await lookup(missing), noProcess(5));
    await assert.rejects(readFile(filename(missing)), { code: 'ENOENT' });
    assert.deepEqual(await lookup(sample.pending), noProcess(3));

    const exited = await lookup(sample.exited);
    const existing = await readFile(filename(sample.exited));
    assert.equal(exited[0], 2);
    assert.equal(exited.readUInt32LE(1), existing.readUInt32LE(69));
    assert.equal(exited.readBigInt64LE(5), existing.readBigInt64LE(73));
    assert.equal(exited[13], 2);
    const running = await lookup(sample.running);
    assert.equal(running[0], 2);
    assert.equal(running.readUInt32LE(1), ready.grandchild);
    assert.equal(running.readBigInt64LE(5), BigInt(sample.creationTime));
    assert.equal(running[13], 1);

    const legacyWithMode = Buffer.from(existing.subarray(0, 81));
    legacyWithMode[3] = '2'.charCodeAt(0);
    await writeFile(filename(sample.exited), legacyWithMode);
    assert.deepEqual(await lookup(sample.exited), noProcess(3));
    assert.deepEqual(await readFile(filename(sample.exited)), legacyWithMode);
    const legacyWithoutMode = Buffer.concat([legacyWithMode.subarray(0, 68), legacyWithMode.subarray(69)]);
    legacyWithoutMode[3] = '1'.charCodeAt(0);
    await writeFile(filename(sample.exited), legacyWithoutMode);
    assert.deepEqual(await lookup(sample.exited), noProcess(3));
    assert.deepEqual(await readFile(filename(sample.exited)), legacyWithoutMode);
    await writeFile(filename(sample.exited), existing);

    // A previous creation identity must not be mistaken for the new occupant of its PID.
    const runningFile = await readFile(filename(sample.running));
    const wrongTime = Buffer.from(runningFile);
    wrongTime.writeBigInt64LE(running.readBigInt64LE(5) - 1n, 73);
    await writeFile(filename(sample.running), wrongTime);
    const reused = await lookup(sample.running);
    assert.equal(reused[0], 2);
    assert.equal(reused[13], 2);
    await writeFile(filename(sample.running), runningFile);

    const originalEpoch = authorization.authorityEpoch;
    authorization.authorityEpoch++;
    authorization.recordRevision++;
    await writeFile(authorizationPath, JSON.stringify(authorization));
    assert.deepEqual(await lookup(sample.running, profile, originalEpoch), noProcess(6));
    assert.deepEqual(await lookup(sample.running), running);

    run.child.stdin.end();
    assert.deepEqual(await within(run.exit), [23, null]);
    await requireGone(ready.grandchild);
    await unlink(join(f.directory, 'fixture-ready.json'));
    run = start(f, { profile: 'Probe.GameLaunch' });
    const reconnected = await run.ready;
    assert.notEqual(reconnected.launchPipe, ready.launchPipe);
    const recovered = Buffer.from(running);
    recovered[13] = 2;
    assert.deepEqual(await lookup(sample.running), recovered);
    assert.deepEqual(await lookup(sample.pending), noProcess(3));

    const aliased = randomBytes(16).toString('hex');
    await link(filename(sample.running), filename(aliased));
    try {
      assert.deepEqual(await lookup(aliased), noProcess(3));
      const startAlias = launchFrame(0x31, aliased, profile, authorization.authorityEpoch);
      assert.deepEqual(await exchangeLaunch(run, startAlias), noProcess(3));
      assert.deepEqual(await readFile(filename(sample.running)), runningFile);
    } finally { await unlink(filename(aliased)); }
    assert.deepEqual(await lookup(sample.running, { ...profile, internalToken: '0'.repeat(64) }), noProcess(6));
    profile.profileInstanceId = randomBytes(16).toString('hex');
    profile.grantEpoch = ++authorization.recordRevision;
    await writeFile(authorizationPath, JSON.stringify(authorization));
    assert.deepEqual(await lookup(sample.running), noProcess(6));
    profile.scopeMask = 0;
    await writeFile(authorizationPath, JSON.stringify(authorization));
    assert.deepEqual(await lookup(sample.running), noProcess(6));

    run.child.stdin.end();
    assert.deepEqual(await within(run.exit), [23, null]);
    await requireGone(reconnected.grandchild);
  } finally {
    if (run && run.child.exitCode === null && run.child.signalCode === null) {
      run.child.kill();
      await within(run.exit);
    }
    cleanup(owned);
  }
});

test('正式 MCP 静默启动与回查：stdio 与 HTTP 共用原回执、Control 和单次处理', { timeout: 35000 }, async () => {
  const environment = `probe-${randomBytes(12).toString('hex')}`;
  const options = { encoding: 'utf8', windowsHide: true, timeout: 12000 };
  await mkdir(join(process.env.USERPROFILE, '.skylineslink', 'environments'), { recursive: true });
  const owned = JSON.parse(execFileSync(processProbe, ['history-fixture', environment], options));
  const clients = [];
  const launchers = [];
  let holder;
  try {
    const f = await fixture(true, environment);
    const directory = join(f.directory, 'connection');
    const authorizationPath = join(directory, 'authorization.json');
    const sample = JSON.parse(execFileSync(processProbe, ['game-launch-authority-fixture', environment], options));
    const state = JSON.parse(await readFile(authorizationPath, 'utf8'));
    const profile = state.profiles[0];
    const bearer = randomBytes(32).toString('hex');
    profile.externalHttpToken = bearer;
    await writeFile(authorizationPath, JSON.stringify(state));
    const argumentsForLauncher = ['--profile', profile.profileId, '--environment', environment];
    const stdio = new Client({ name: 'cold-launch-stdio', version: '1' }, { capabilities: {}, versionNegotiation: { mode: 'legacy' } });
    clients.push(stdio);
    await within(stdio.connect(new StdioClientTransport({ command: launcher, args: argumentsForLauncher, stderr: 'pipe' })));
    assert.equal(stdio.getNegotiatedProtocolVersion(), '2025-11-25');
    await assert.rejects(readFile(join(directory, 'discovery.json')), { code: 'ENOENT' });

    const reserve = createServer();
    await new Promise((ok, fail) => { reserve.once('error', fail); reserve.listen(0, '127.0.0.1', ok); });
    const port = reserve.address().port;
    await new Promise(ok => reserve.close(ok));
    const url = new URL(`http://127.0.0.1:${port}/mcp`);
    async function openHttp() {
      const child = spawn(launcher, [...argumentsForLauncher, '--http-port', String(port)], { windowsHide: true, stdio: 'ignore' });
      const closed = once(child, 'close');
      launchers.push({ child, closed });
      let ready = false;
      const deadline = performance.now() + 5000;
      while (!ready && child.exitCode === null && performance.now() < deadline) {
        const response = await fetch(url, { signal: AbortSignal.timeout(250) }).catch(() => undefined);
        if (response) { assert.equal(response.status, 401); await response.arrayBuffer(); ready = true; }
        else await sleep(35);
      }
      assert.ok(ready, `HTTP Launcher did not listen before game discovery on port ${port} (${child.exitCode === null ? child.signalCode ?? 'timeout' : 'exit ' + child.exitCode})`);
      const client = new Client({ name: 'cold-launch-http', version: '1' },
        { capabilities: {}, versionNegotiation: { mode: { pin: '2026-07-28' } } });
      clients.push(client);
      await within(client.connect(new StreamableHTTPClientTransport(url,
        { requestInit: { headers: { authorization: `Bearer ${bearer}` } } })));
      assert.equal(client.getNegotiatedProtocolVersion(), '2026-07-28');
      return { client, closed };
    }
    const http = await openHttp();
    const lookup = (client, requestId) => client.callTool({ name: 'skylines_game_launch_get', arguments: { requestId } });
    const launch = (client, requestId, hideWindow, lowPower) => client.callTool({ name: 'skylines_game_launch',
      arguments: { requestId, hideWindow, lowPower } });
    const missing = randomBytes(16).toString('hex');
    for (const client of [stdio, http.client]) {
      const [created, pending, unknown] = await Promise.all([lookup(client, sample.exited), lookup(client, sample.pending), lookup(client, missing)]);
      assert.notEqual(created.isError, true);
      assert.equal(created.structuredContent.requestId, sample.exited);
      assert.equal(created.structuredContent.result.kind, 'created');
      assert.equal(created.structuredContent.result.processState, 'not-running');
      assert.match(created.structuredContent.result.createdAtUtc, /\.\d{7}Z$/);
      assert.equal(created.structuredContent.result.windowAttachment, 'unconfirmed');
      for (const requestId of [sample.attached, sample.differentDpi]) {
        const observed = await lookup(client, requestId);
        assert.notEqual(observed.isError, true);
        assert.equal(observed.structuredContent.requestId, requestId);
        assert.equal(observed.structuredContent.result.processState, 'not-running');
        assert.equal(observed.structuredContent.result.windowAttachment, 'attached');
        assert.deepEqual((await launch(client, requestId, true, true)).structuredContent, observed.structuredContent);
      }
      assert.deepEqual(pending.structuredContent, { requestId: sample.pending, result: { kind: 'outcome-unknown' } });
      const staged = { requestId: sample.prepared, result: { kind: 'outcome-unknown' } };
      assert.deepEqual((await lookup(client, sample.prepared)).structuredContent, staged);
      assert.deepEqual((await launch(client, sample.prepared, true, true)).structuredContent, staged);
      assert.deepEqual((await lookup(client, sample.failed)).structuredContent,
        { requestId: sample.failed, result: { kind: 'not-started' } });
      const denied = (await launch(client, sample.failed, true, true)).structuredContent.error;
      assert.equal(denied.code, 'GAME_LAUNCH_NOT_STARTED');
      assert.equal(denied.mayHaveApplied, false);
      assert.deepEqual(unknown.structuredContent, { requestId: missing, result: { kind: 'no-receipt' } });
      for (const requestId of sample.unreadable) {
        const path = join(directory, `game-launch-${requestId}.receipt`);
        const previous = await readFile(path);
        const uncertain = { requestId, result: { kind: 'outcome-unknown' } };
        assert.deepEqual((await lookup(client, requestId)).structuredContent, uncertain);
        assert.deepEqual((await launch(client, requestId, true, true)).structuredContent, uncertain);
        assert.deepEqual(await readFile(path), previous);
      }
      assert.deepEqual((await launch(client, sample.exited, false, true)).structuredContent, created.structuredContent);
      assert.deepEqual((await launch(client, sample.pending, true, false)).structuredContent, pending.structuredContent);
    }
    const cli = spawnSync(launcher, ['--cli', ...argumentsForLauncher, 'call', 'game.launch.get',
      '--json', JSON.stringify({ requestId: sample.differentDpi })], options);
    assert.ifError(cli.error);
    assert.equal(cli.status, 0, cli.stdout);
    const cliReceipt = JSON.parse(cli.stdout).result;
    assert.equal(cliReceipt.requestId, sample.differentDpi);
    assert.equal(cliReceipt.result.windowAttachment, 'attached');
    const failedCli = spawnSync(launcher, ['--cli', ...argumentsForLauncher, 'call', 'game.launch.get',
      '--json', JSON.stringify({ requestId: sample.failed })], options);
    assert.ifError(failedCli.error);
    assert.equal(failedCli.status, 0, failedCli.stdout);
    assert.deepEqual(JSON.parse(failedCli.stdout).result, { requestId: sample.failed, result: { kind: 'not-started' } });
    assert.equal((await lookup(stdio, '0'.repeat(32))).structuredContent.error.code, 'INVALID_ARGUMENT');
    assert.equal((await launch(stdio, '0'.repeat(32), false, true)).structuredContent.error.code, 'INVALID_ARGUMENT');

    holder = await boundaryProbe('hold-file', join(directory, 'authority.lock'));
    const blocked = await launch(http.client, missing, true, true);
    // With the claim lock held, the worker may first find an earlier local
    // preflight refusal. Claim contention itself is tested with the real lock.
    assert.ok(['GAME_LAUNCH_NOT_STARTED', 'GAME_TARGET_UNVERIFIED', 'GAME_LOCAL_MOD_REMOVED', 'GAME_ALREADY_RUNNING']
      .includes(blocked.structuredContent.error.code));
    assert.equal(blocked.structuredContent.error.mayHaveApplied, false);
    assert.deepEqual((await lookup(stdio, missing)).structuredContent, { requestId: missing, result: { kind: 'no-receipt' } });
    await holder.stop(); holder = undefined;

    profile.scopeMask = 1;
    profile.grantEpoch = ++state.recordRevision;
    await writeFile(authorizationPath, JSON.stringify(state));
    assert.deepEqual(await within(http.closed), [0, null]);
    assert.equal((await lookup(stdio, sample.exited)).structuredContent.error.code, 'UNAUTHORIZED');
    assert.equal((await launch(stdio, sample.exited, true, false)).structuredContent.error.code, 'UNAUTHORIZED');

    const currentVersion = JSON.parse(await readFile(join(root, 'package.json'), 'utf8')).version;
    await writeFile(join(directory, 'discovery.json'), JSON.stringify({
      productId: 'skylineslink', productVersion: currentVersion, contractVersion: '2', environmentId: environment,
      instanceId: randomBytes(16).toString('hex'), authorityEpoch: state.authorityEpoch, processId: process.pid,
      pipeName: 'skylineslink-absent-' + randomBytes(16).toString('hex'), coreManifestSha256: f.manifestSha256,
    }));
    const readOnly = await openHttp();
    assert.equal((await lookup(readOnly.client, sample.exited)).structuredContent.error.code, 'UNAUTHORIZED');
    assert.equal((await launch(readOnly.client, sample.exited, true, true)).structuredContent.error.code, 'UNAUTHORIZED');
    const presentation = await readOnly.client.callTool({ name: 'skylines_game_launch_presentation_get', arguments: { requestId: sample.exited } });
    assert.equal(presentation.structuredContent.error.code, 'UNAUTHORIZED');
  } finally {
    await Promise.allSettled(clients.map(client => client.close()));
    for (const { child, closed } of launchers) {
      if (child.exitCode === null && child.signalCode === null) child.kill();
      await within(closed);
    }
    await holder?.stop();
    cleanup(owned);
  }
});

test('进程创建时已有Job归属，且不继承额外可继承句柄', () => {
  const probe = join(root, 'artifacts/dotnet/bin/SkylinesLink.ProcessProbe/debug/SkylinesLink.ProcessProbe.exe');
  const observed = JSON.parse(execFileSync(probe, [], { windowsHide: true, encoding: 'utf8' }));
  assert.deepEqual(observed, { inJob: true, inheritedUnrelatedHandle: false });
});

for (const scope of ['read', 'control']) test(`首次本机 ${scope} 只发布一个私有档案并保留现有授权`, { timeout: 8000 }, () => {
  const evidence = execFileSync(processProbe, ['initial-local-access', join(root, 'artifacts'), scope], {
    windowsHide: true, encoding: 'utf8', timeout: 5000,
  });
  assert.deepEqual(JSON.parse(evidence), { firstAccessVerified: true });
});

test('Managed Deployment实际运行同源Task固定向量且不引入Application或Newtonsoft', { timeout: 8000 }, async () => {
  const filename = join(root, 'contracts/fixtures/task-rules-vectors.json');
  const vectors = JSON.parse(await readFile(filename, 'utf8'));
  const observed = JSON.parse(execFileSync(processProbe, ['task-rules', filename], {
    windowsHide: true, encoding: 'utf8', timeout: 5000, maxBuffer: 16384,
  }));
  assert.equal(observed.kind, 'task-rules'); assert.equal(observed.runtimeMajor, 10); assert.equal(observed.managed, true);
  assert.equal(observed.ruleAssembly, 'SkylinesLink.Deployment');
  assert.equal(observed.hashes, vectors.hashes.length); assert.equal(observed.transitions, vectors.transitions.length);
  const forbidden = /(?:Newtonsoft\.Json|SkylinesLink\.(?:Application|Contracts|Infrastructure))/;
  assert.equal(observed.references.some(name => forbidden.test(name)), false);
  assert.equal(observed.consumerReferences.some(name => forbidden.test(name)), false);
  const dependencies = await readFile(join(dirname(processProbe), 'SkylinesLink.ProcessProbe.deps.json'), 'utf8');
  assert.equal(forbidden.test(dependencies), false, 'the actual Managed consumer dependency manifest stays on the Desktop boundary');
});

for (const modern of [false, true]) test(`官方SDK ${modern ? '2026' : '2025'} → 启动器 → 随包Node → 产品Host`, { timeout: 20000 }, async () => {
  const f = await fixture(true);
  const transport = new StdioClientTransport({ command: launcher, args: ['--profile', 'probe.with_id', '--environment', f.environment], stderr: 'pipe' });
  const client = new Client({ name: 'packaged-foundation-probe', version: '0.1.0' }, { capabilities: {}, versionNegotiation: { mode: modern ? { pin: '2026-07-28' } : 'legacy' } });
  try {
    await client.connect(transport);
    assert.equal(client.getNegotiatedProtocolVersion(), modern ? '2026-07-28' : '2025-11-25');
    assert.deepEqual((await client.listTools()).tools.map(tool => tool.name).sort(), productToolNames);
    const result = await client.callTool({ name: 'skylines_context', arguments: {} });
    assert.equal(result.isError, true);
    assert.equal(result.structuredContent.error.code, 'GAME_UNAVAILABLE');
    assert.equal(Object.hasOwn(result.structuredContent.error, 'mayHaveApplied'), false);
    assert.deepEqual(JSON.parse(result.content[0].text), result.structuredContent);
    const selector = { kind: 'submissionKey', submissionKey: { writeContextId: 'known-before-submit', requestId: 'original-request' } };
    const query = await client.callTool({ name: 'skylines_operation_get', arguments: { selector } });
    assert.equal(query.isError, true);
    assert.equal(query.structuredContent.error.code, 'GAME_UNAVAILABLE');
    assert.deepEqual(query.structuredContent.error.selector, selector);
    assert.equal(Object.hasOwn(query.structuredContent.error, 'mayHaveApplied'), false);
    // Actual bundled Host data remains readable after the one failed game discovery.
    // There is no separate guide file, service or client-specific prompt in this fixture.
    for (const language of ['en', 'zh-CN']) {
      const search = await client.callTool({ name: 'skylines_guidance_search', arguments: { language } });
      assert.notEqual(search.isError, true); assert.equal(search.structuredContent.results.length, 5);
      assert(search.structuredContent.results.some(guide => guide.guideId === 'module-runtime'));
      assert(search.structuredContent.results.some(guide => guide.guideId === 'building-inspection'));
      const guide = await client.callTool({ name: 'skylines_guidance_get', arguments: { guideId: search.structuredContent.results[0].guideId, language } });
      assert.notEqual(guide.isError, true); assert.equal(guide.structuredContent.sourceKind, 'productGuide');
      assert.equal(guide.structuredContent.language, language);
      assert.deepEqual(JSON.parse(guide.content[0].text), guide.structuredContent);
    }
    const described = await client.callTool({ name: 'skylines_capability_describe', arguments: {
      capabilityId: operationLookup.id, schemaRevision: operationLookup.schemaRevision,
    } });
    assert.notEqual(described.isError, true);
    assert.equal(described.structuredContent.schemaRevision, operationLookup.schemaRevision);
    assert.equal(described.structuredContent.outputSchema.$id, operationLookupSchema.$id);
  } finally { await client.close(); cleanup(f); }
});

test('完整离线链路：SDK → 启动器 → 产品Host → 私有发现 → net48，撤权立即拒绝', { timeout: 45000 }, async t => {
  const f = await fixture(true);
  const probePath = runtimeProbe;
  const probe = spawn(probePath, ['--serve'], { windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'] });
  const closed = once(probe, 'close');
  // The fixture owns the child even when startup fails before the first response.
  closed.catch(() => {});
  const lines = createInterface({ input: probe.stdout });
  const iterator = lines[Symbol.asyncIterator]();
  const read = async (expected, deadline) => {
    const line = await within(iterator.next(), deadline, `net48 探针等待 ${expected}`);
    if (line.done) throw new Error(`net48 探针在 ${expected} 回复前退出`);
    const response = JSON.parse(line.value);
    assert.equal(response.kind, expected);
    return response;
  };
  let diagnostics = '';
  probe.stderr.on('data', chunk => { diagnostics = (diagnostics + chunk.toString()).slice(-4096); });
  const internalToken = randomBytes(32).toString('hex');
  const externalHttpToken = randomBytes(32).toString('hex');
  const transport = new StdioClientTransport({ command: launcher, args: ['--profile', 'Probe.With_Id', '--environment', f.environment.toUpperCase()], stderr: 'pipe' });
  const client = new Client({ name: 'offline-full-chain', version: '0.1.0' }, { capabilities: {}, versionNegotiation: { mode: { pin: '2026-07-28' } } });
  t.after(async () => {
    try { await within(client.close(), 8000, 'MCP SDK 关闭连接'); }
    finally {
      try {
        if (probe.exitCode === null && probe.signalCode === null) probe.stdin.end('stop\n');
        assert.deepEqual(await within(closed, 8000, 'net48 探针正常退出'), [0, null]);
      } catch (error) {
        if (probe.exitCode === null && probe.signalCode === null) {
          probe.kill();
          await within(closed, 5000, 'net48 探针强制清理');
        }
        throw error;
      } finally { lines.close(); cleanup(f); }
    }
  });
  const call = (name, args, stage) => within(client.callTool({ name, arguments: args }), 8000, stage);
  probe.stdin.write(JSON.stringify({ privateDirectory: join(f.directory, 'connection'), environmentId: f.environment,
    coreManifestSha256: f.manifestSha256, profileId: 'Probe.With_Id', internalToken, externalHttpToken, initialize: true, deadlineMilliseconds: 5000 }) + '\n');
  const ready = await read('ready', 12000);
  if (JSON.stringify(ready).includes(internalToken) || JSON.stringify(ready).includes(externalHttpToken)) throw new Error('探针公开状态泄露测试凭据');
  const discoveryPath = join(f.directory, 'connection', 'discovery.json');
  assert.equal(resolve(await realpath(discoveryPath)).toLowerCase(), resolve(discoveryPath).toLowerCase(), '统一连接文件不得进入客户端私有重定向目录');
  await within(client.connect(transport), 12000, 'MCP SDK 初始化');
  assert.deepEqual((await within(client.listTools(), 8000, 'MCP SDK 列出工具')).tools.map(tool => tool.name).sort(), productToolNames);
  const result = await call('skylines_context', {}, 'MCP SDK 读取菜单上下文');
  if (result.isError) {
    const code = result.structuredContent?.error?.code;
    throw new Error(typeof code === 'string' && /^[A-Z_]+$/.test(code) ? `完整离线连接失败：${code}` : '完整离线连接失败');
  }
  assert.equal(result.structuredContent.instanceId, ready.instanceId);
  assert.equal(result.structuredContent.contractVersion, '6');
  assert.equal(result.structuredContent.menuGeneration, '0');
  assert.equal(result.structuredContent.gameState, 'menu');
  assert.equal(result.structuredContent.world, null);
  assert.deepEqual(JSON.parse(result.content[0].text), result.structuredContent);
  probe.stdin.write('load-known-city\n');
  const loaded = await read('loaded');
  const loadedContext = await call('skylines_context', {}, 'MCP SDK 读取已加载城市上下文');
  assert.notEqual(loadedContext.isError, true);
  assert.deepEqual(loadedContext.structuredContent.world,
    { generation: String(loaded.generation), cityId: 'fixture-city', sourceSaveAssetId: 'a'.repeat(32),
      sourceSaveProviderId: 'local', sourceSaveFingerprint: null });
  const lookup = await call('skylines_operation_get', { selector: { kind: 'operationId', operationId: 'missing' } }, 'MCP SDK 查询操作回执');
  assert.notEqual(lookup.isError, true);
  assert.deepEqual(lookup.structuredContent, { selector: { kind: 'operationId', operationId: 'missing' },
    result: { kind: 'live', instanceId: ready.instanceId, lookup: { kind: 'absent' } } });
  probe.stdin.write('revoke\n');
  await read('revoked');
  const denied = await call('skylines_context', {}, 'MCP SDK 复验撤权结果');
  assert.equal(denied.isError, true);
  assert.equal(denied.structuredContent.error.code, 'UNAUTHORIZED');
  if (diagnostics.includes(internalToken) || diagnostics.includes(externalHttpToken)) throw new Error('探针诊断泄露测试凭据');
});

// Public SDK transport contract, with directly owned Launcher stdio so graceful
// EOF evidence cannot be confused with the SDK's eventual child termination.
function historyLauncherTransport(fixture) {
  const child = spawn(launcher, ['--profile', 'History.FullChain', '--environment', fixture.environment], { windowsHide: true, stdio: 'pipe' });
  const reader = new ReadBuffer({ maxBufferSize: 131072 });
  let failure, started = false, closing, inputBytes = 0, outputBytes = 0, diagnosticBytes = 0;
  const fail = error => { failure ??= error; if (child.exitCode === null && child.signalCode === null) child.kill(); };
  const streams = [child.stdin, child.stdout, child.stderr];
  const streamClose = streams.map(stream => new Promise(resolveClose => stream.once('close', resolveClose)));
  for (const stream of streams) stream.on('error', () => fail(new Error('History Launcher fixture stream failed.')));
  child.on('error', () => fail(new Error('History Launcher fixture failed to start.')));
  const childClose = new Promise(resolveClose => child.once('close', (code, signal) => resolveClose({ code, signal })));
  const closed = Promise.all([childClose, ...streamClose]);
  child.stderr.on('data', chunk => { diagnosticBytes += chunk.length; if (diagnosticBytes > 4096) fail(new Error('History Launcher diagnostic bound exceeded.')); });
  child.stdout.on('data', chunk => {
    try {
      outputBytes += chunk.length;
      if (outputBytes > 1048576) throw new Error('History Launcher response bound exceeded.');
      reader.append(chunk);
      for (let message = reader.readMessage(); message !== null; message = reader.readMessage()) transport.onmessage?.(message);
    } catch (error) { fail(error); transport.onerror?.(error); }
  });
  child.stdout.once('close', () => { reader.clear(); transport.onclose?.(); });
  const transport = {
    start: async () => { if (started) throw new Error('History Launcher transport cannot restart.'); started = true; },
    send: async message => {
      if (failure) throw failure;
      const bytes = serializeMessage(message); inputBytes += Buffer.byteLength(bytes);
      if (inputBytes > 131072) throw new Error('History Launcher request bound exceeded.');
      await new Promise((resolveWrite, reject) => child.stdin.write(bytes, error => error ? reject(error) : resolveWrite()));
    },
    close: () => closing ??= (async () => {
      try {
        child.stdin.end();
        const [result] = await within(closed, 6000);
        if (failure) throw failure;
        assert.equal(result.code, 0); assert.equal(result.signal, null); assert.equal(diagnosticBytes, 0);
      } catch (error) {
        fail(error); await within(closed, 5000); throw error;
      }
    })(),
  };
  return transport;
}

const mixedHistoryScenarios = [
  { name: '任务与加载原键', options: {} },
  { name: '存档与模拟', options: { includeSave: true, includeAutosave: true, includeSimulation: true, includeAdvance: true,
    includeMilestone: true, includeDevelopment: true, includeLandPurchase: true } },
  { name: '退出身份与续接', options: { includeSave: true, includeLoadReason: true, includeResume: true, includeExit: true } },
  { name: '路网拆分与部分结果', options: { includeRoadBuild: true, includeRoadSplit: true, includeRoadZoning: true } },
  { name: '命名、分区、建筑与结算', options: { includeSave: true, includeObjectName: true, includeZonePaint: true,
    includeRoadBuild: true, includeBuildingBuild: true, includeFixedUpgrade: true, includeRoadZoning: true, includeRoadZoningSettlement: true } },
];
for (const { name, options } of mixedHistoryScenarios) test(`完整MCP混合历史：当前检查点经固定 Launcher 保留原查询（${name}）`, { timeout: 45000 }, async () => {
  const { includeSave, includeAutosave, includeSimulation, includeAdvance, includeMilestone, includeDevelopment, includeLandPurchase,
    includeLoadReason, includeExit, includeObjectName, includeZonePaint, includeRoadBuild, includeBuildingBuild, includeRoadSplit,
    includeFixedUpgrade, includeRoadZoning, includeRoadZoningSettlement } = options;
  const environment = `probe-${randomBytes(12).toString('hex')}`;
  const directory = join(process.env.USERPROFILE, '.skylineslink', 'environments', environment);
  const token = randomBytes(32).toString('hex');
  let client, exitProbe, exitProbeClosed;
  try {
    let exitHost, exitProbeLines;
    if (includeExit) {
      exitProbe = spawn(processProbe, ['hold-child-exit'], { windowsHide: true, stdio: ['pipe', 'pipe', 'inherit'] });
      exitProbeClosed = once(exitProbe, 'close');
      exitProbeClosed.catch(() => {});
      exitProbe.stdin.on('error', () => {});
      exitProbeLines = createInterface({ input: exitProbe.stdout, crlfDelay: Infinity })[Symbol.asyncIterator]();
      exitHost = JSON.parse((await within(exitProbeLines.next())).value);
    }
    const probe = await runHistoryProbe(runtimeProbe, ['--mixed-history-probe'], {
      environmentId: environment, profileId: 'History.FullChain', internalToken: token, ...options, exitHost,
    }, { maximum: 16384, secret: token });
    assert.equal(probe.code, 0);
    const ready = probe.value;
    assert.equal(ready.kind, 'mixed-history-ready'); assert.equal(ready.fixture, 'synthetic-known-facts-no-game');
    assert.equal(await readFile(join(directory, '.owned-probe'), 'utf8'), environment);
    const f = await fixture(true, environment);
    const paths = ['authorization.json', 'operations.history', 'operations.journal'];
    const fingerprint = async () => Object.fromEntries(await Promise.all(paths.map(async path =>
      [path, hash(await readFile(join(directory, 'connection', path)))])));
    const baseline = await fingerprint();
    const bytes = await readFile(join(directory, 'connection/operations.history'));
    assert.equal(bytes.readUInt16LE(4), currentMixedHistoryRevision);
    const document = JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(bytes.subarray(12, -32)));
    const checkpoint = document.base;
    const row = checkpoint.taskRecords.find(value => value.entry.kind === 'taskStopped');
    const selector = { taskId: row.entry.taskId, expectedControlVersion: row.entry.expectedControlVersion };
    client = new Client({ name: 'mixed-public-stop-chain', version: '1' },
      { capabilities: {}, versionNegotiation: { mode: { pin: '2026-07-28' } } });
    await client.connect(historyLauncherTransport(f));
    const readOperation = selector => within(client.callTool({ name: 'skylines_operation_get', arguments: { selector, source: 'history' } }));
    const operationId = { kind: 'operationId', operationId: ready.operationId };
    const operationKey = { kind: 'submissionKey', submissionKey: ready.operationKey };
    const byId = await readOperation(operationId);
    const byKey = await readOperation(operationKey);
    for (const [answer, selector] of [[byId, operationId], [byKey, operationKey]]) {
      assert.notEqual(answer.isError, true);
      const { result } = answer.structuredContent;
      assert.deepEqual(answer.structuredContent.selector, selector);
      assert.equal(result.access, 'offlineLease');
      assert.deepEqual(result.source, { kind: 'mixed', checkpoint: ready.source });
      assert.deepEqual(result.lookup, { kind: 'found', record: checkpoint.records[0] });
      assert.equal(result.lookup.record.load.loadReturnValue, false);
    }
    const uncovered = await readOperation({ kind: 'operationId', operationId: 'not-covered-by-checkpoint' });
    assert.deepEqual(uncovered.structuredContent.result.lookup, { kind: 'unavailable', reason: 'HISTORY_NOT_COVERED' });
    if (includeBuildingBuild) {
      const record = document.buildingBuildRecords.find(row => row.operationId === 'synthetic-building-build');
      const relocation = document.buildingBuildRecords.find(row => row.operationId === 'synthetic-building-relocation');
      assert.equal(document.buildingBuildRecords.length, 2);
      assert.equal(record.target.relocation, undefined);
      assert.deepEqual(record.receipt, { submissionKnowledge: 'unknown', reasonCode: 'BUILDING_APPLY_UNCONFIRMED',
        charge: 950, building: null, notificationQueued: false });
      assert.deepEqual(relocation.target.relocation, { building: { index: 56, version: 3 }, position: [7, 8, 9], rotation: [0, 0, 0, 1] });
      assert.deepEqual(relocation.receipt, { submissionKnowledge: 'submitted', reasonCode: 'BUILDING_RELOCATED',
        charge: 950, building: { index: 56, version: 3 }, notificationQueued: true });
      for (const row of [record, relocation]) {
        const selected = { kind: 'submissionKey', submissionKey: row.submissionKey };
        const answer = await readOperation(selected);
        assert.notEqual(answer.isError, true);
        assert.deepEqual(answer.structuredContent.selector, selected);
        assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'buildingBuildFound', record: row });
        const cli = JSON.parse(execFileSync(launcher, ['--cli', '--profile', 'History.FullChain', '--environment', environment,
          'call', 'operations.get', '--json', JSON.stringify({ selector: selected, source: 'history' })],
          { encoding: 'utf8', windowsHide: true, timeout: 10000 }));
        assert.equal(cli.ok, true);
        assert.deepEqual(cli.result.result.lookup, { kind: 'buildingBuildFound', record: row });
      }
      const relocationIndex = document.buildingBuildRecords.indexOf(relocation);
      await rejectBadCheckpoint(bad => { bad.buildingBuildRecords[relocationIndex].receipt.charge = 951; });
      await rejectBadCheckpoint(bad => { bad.buildingBuildRecords[relocationIndex].receipt.building.version++; });
      await rejectBadCheckpoint(bad => { bad.buildingBuildRecords[relocationIndex].target.relocation = null; });
    }
    if (includeFixedUpgrade) {
      const [record] = document.fixedUpgradeRecords;
      assert.equal(document.fixedUpgradeRecords.length, 1);
      assert.deepEqual(record.receipt, { submissionKnowledge: 'submitted', reasonCode: 'FIXED_UPGRADE_REGISTERED',
        charge: 230, building: { index: 56, version: 3 }, upgrade: { index: 61, version: 1 }, notificationQueued: true, registered: true });
      for (const selected of [{ kind: 'operationId', operationId: record.operationId },
        { kind: 'submissionKey', submissionKey: record.submissionKey }]) {
        const answer = await readOperation(selected);
        assert.notEqual(answer.isError, true);
        assert.deepEqual(answer.structuredContent.selector, selected);
        assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'fixedUpgradeFound', record });
      }
      const cli = JSON.parse(execFileSync(launcher, ['--cli', '--profile', 'History.FullChain', '--environment', environment,
        'call', 'operations.get', '--json', JSON.stringify({ source: 'history',
          selector: { kind: 'submissionKey', submissionKey: record.submissionKey } })],
        { encoding: 'utf8', windowsHide: true, timeout: 10000 }));
      assert.equal(cli.ok, true);
      assert.deepEqual(cli.result.result.lookup, { kind: 'fixedUpgradeFound', record });
      await rejectBadCheckpoint(bad => { bad.fixedUpgradeRecords[0].receipt.upgrade = record.receipt.building; });
    }
    if (includeRoadZoning) {
      const [record] = document.roadZoningRecords;
      assert.equal(document.roadZoningRecords.length, 1);
      assert.equal(record.target.query.enabledSides, 'left');
      if (includeRoadZoningSettlement) {
        assert.equal(record.target.expectedNetAmount, -100);
        assert.deepEqual(record.receipt, { submissionKnowledge: 'unknown', reasonCode: 'ROAD_ZONING_APPLY_UNCONFIRMED',
          observedEnabledSides: null, cellsVerified: false, entrancesVerified: false, settledNetAmount: -40 });
      } else {
        assert.deepEqual(record.receipt, { submissionKnowledge: 'submitted', reasonCode: 'ROAD_ZONING_APPLIED',
          observedEnabledSides: 'left', cellsVerified: true, entrancesVerified: true, settledNetAmount: null });
      }
      for (const selected of [{ kind: 'operationId', operationId: record.operationId },
        { kind: 'submissionKey', submissionKey: record.submissionKey }]) {
        const answer = await readOperation(selected);
        assert.notEqual(answer.isError, true);
        assert.deepEqual(answer.structuredContent.selector, selected);
        assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'roadZoningFound', record });
      }
      const cli = JSON.parse(execFileSync(launcher, ['--cli', '--profile', 'History.FullChain', '--environment', environment,
        'call', 'operations.get', '--json', JSON.stringify({ source: 'history',
          selector: { kind: 'submissionKey', submissionKey: record.submissionKey } })],
        { encoding: 'utf8', windowsHide: true, timeout: 10000 }));
      assert.equal(cli.ok, true);
      assert.deepEqual(cli.result.result.lookup, { kind: 'roadZoningFound', record });
      await rejectBadCheckpoint(bad => { bad.roadZoningRecords[0].receipt.observedEnabledSides = 'right'; });
      await rejectBadCheckpoint(bad => { bad.roadZoningRecords[0].target.query.scope.generation = '9'; });
      if (includeRoadZoningSettlement)
        await rejectBadCheckpoint(bad => { bad.roadZoningRecords[0].receipt.settledNetAmount = -101; });
    }
    if (includeRoadBuild) {
      const record = document.roadBuildRecords.find(row => row.receipt.submissionKnowledge === 'submitted');
      const recordIndex = document.roadBuildRecords.indexOf(record);
      assert.deepEqual(record.target.query.scope, { instanceId: record.sourceContext.instanceId, generation: record.sourceContext.generation });
      assert.equal(record.target.query.end.x, 126.5);
      assert.deepEqual(record.receipt, { submissionKnowledge: 'submitted', reasonCode: 'ROAD_PUBLISHED', charge: 740,
        edges: [{ index: 82, version: 4 }, { index: 31, version: 9 }] });
      for (const selected of [{ kind: 'operationId', operationId: record.operationId },
        { kind: 'submissionKey', submissionKey: record.submissionKey }]) {
        const answer = await readOperation(selected);
        assert.notEqual(answer.isError, true);
        assert.deepEqual(answer.structuredContent.selector, selected);
        assert.equal(answer.structuredContent.result.access, 'offlineLease');
        assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'roadBuildFound', record });
      }
      const cli = JSON.parse(execFileSync(launcher, ['--cli', '--profile', 'History.FullChain', '--environment', environment,
        'call', 'operations.get', '--json', JSON.stringify({ selector: { kind: 'submissionKey', submissionKey: record.submissionKey }, source: 'history' })],
        { encoding: 'utf8', windowsHide: true, timeout: 10000 }));
      assert.equal(cli.ok, true);
      assert.deepEqual(cli.result.result.lookup, { kind: 'roadBuildFound', record });
      await rejectBadCheckpoint(bad => { bad.roadBuildRecords[recordIndex].receipt.edges[1].index = 82; });
      await rejectBadCheckpoint(bad => { bad.roadBuildRecords[recordIndex].target.query.scope.generation = '0'; });
      if (includeRoadSplit) {
        const split = document.roadBuildRecords.find(row => row.operationId === 'synthetic-road-split');
        const splitIndex = document.roadBuildRecords.indexOf(split);
        assert.deepEqual(split.receipt.replacements, [{ original: { index: 27, version: 3 }, junction: { index: 56, version: 4 },
          before: { index: 61, version: 5 }, after: { index: 44, version: 7 } }]);
        const selected = { kind: 'submissionKey', submissionKey: split.submissionKey };
        const answer = await readOperation(selected);
        assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'roadBuildFound', record: split });
        const cli = JSON.parse(execFileSync(launcher, ['--cli', '--profile', 'History.FullChain', '--environment', environment,
          'call', 'operations.get', '--json', JSON.stringify({ selector: selected, source: 'history' })],
          { encoding: 'utf8', windowsHide: true, timeout: 10000 }));
        assert.equal(cli.ok, true);
        assert.deepEqual(cli.result.result.lookup, { kind: 'roadBuildFound', record: split });
        await rejectBadCheckpoint(bad => { bad.roadBuildRecords[splitIndex].receipt.replacements[0].original.version++; });
        await rejectBadCheckpoint(bad => { bad.roadBuildRecords[splitIndex].receipt.replacements[0].after.index = 61; });
      }
      if (!includeBuildingBuild) {
        const partial = document.roadBuildRecords.find(row => row.operationId === 'synthetic-road-partial');
        assert.deepEqual(partial.receipt, { submissionKnowledge: 'unknown', reasonCode: 'ROAD_APPLY_UNCONFIRMED', charge: 950, edges: [] });
        const selector = { kind: 'submissionKey', submissionKey: partial.submissionKey };
        const answer = await readOperation(selector);
        assert.notEqual(answer.isError, true);
        assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'roadBuildFound', record: partial });
        const partialCli = JSON.parse(execFileSync(launcher, ['--cli', '--profile', 'History.FullChain', '--environment', environment,
          'call', 'operations.get', '--json', JSON.stringify({ selector, source: 'history' })],
          { encoding: 'utf8', windowsHide: true, timeout: 10000 }));
        assert.equal(partialCli.ok, true);
        assert.deepEqual(partialCli.result.result.lookup, { kind: 'roadBuildFound', record: partial });
        const partialIndex = document.roadBuildRecords.indexOf(partial);
        await rejectBadCheckpoint(bad => { bad.roadBuildRecords[partialIndex].receipt.submissionKnowledge = 'notSubmitted'; });
      }
    }
    if (includeZonePaint) {
      const [record] = document.zonePaintRecords;
      assert.equal(document.zonePaintRecords.length, 1);
      assert.equal(record.operationId, 'synthetic-zone-paint');
      assert.deepEqual(record.target.selection.scope, { instanceId: record.sourceContext.instanceId, generation: record.sourceContext.generation });
      assert.deepEqual(record.target.selection.points, [{ x: 0, z: 0 }, { x: 24.125, z: 0 }, { x: 24.125, z: 16 }]);
      assert.equal(record.target.selection.target, null);
      assert.equal(record.target.candidateVersion, 'f'.repeat(64));
      assert.deepEqual(record.receipt, { submissionKnowledge: 'submitted', reasonCode: 'ZONE_PAINT_READBACK_INCOMPLETE',
        plannedCells: 2, verifiedCells: 1 });
      for (const selected of [{ kind: 'operationId', operationId: record.operationId },
        { kind: 'submissionKey', submissionKey: record.submissionKey }]) {
        const answer = await readOperation(selected);
        assert.notEqual(answer.isError, true);
        assert.deepEqual(answer.structuredContent.selector, selected);
        assert.equal(answer.structuredContent.result.access, 'offlineLease');
        assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'zonePaintFound', record });
      }
      const cli = JSON.parse(execFileSync(launcher, ['--cli', '--profile', 'History.FullChain', '--environment', environment,
        'call', 'operations.get', '--json', JSON.stringify({ selector: { kind: 'submissionKey', submissionKey: record.submissionKey }, source: 'history' })],
        { encoding: 'utf8', windowsHide: true, timeout: 10000 }));
      assert.equal(cli.ok, true);
      assert.deepEqual(cli.result.result.lookup, { kind: 'zonePaintFound', record });
      await rejectBadCheckpoint(bad => { bad.zonePaintRecords[0].receipt.verifiedCells = 3; });
      await rejectBadCheckpoint(bad => { bad.zonePaintRecords[0].target.selection.scope.instanceId = 'another-instance'; });
    }
    if (includeObjectName) {
      const cli = JSON.parse(execFileSync(launcher, ['--cli', '--profile', 'History.FullChain', '--environment', environment,
        'call', 'operations.get', '--json', JSON.stringify({ selector: operationKey, source: 'history' })],
        { encoding: 'utf8', windowsHide: true, timeout: 10000 }));
      assert.ok(Number.isSafeInteger(cli.result.result.ageMs) && cli.result.result.ageMs >= 0);
      // The history age is calculated when each client reads the same checkpoint.
      cli.result.result.ageMs = byKey.structuredContent.result.ageMs;
      assert.deepEqual(cli, { ok: true, tool: 'skylines_operation_get', result: byKey.structuredContent });
      const [record] = document.objectNameRecords;
      assert.deepEqual(record.target, { requestedIndex: 42, requestedVersion: 7, targetIndex: 99, targetVersion: 3, name: null });
      assert.deepEqual(record.receipt.readback, { customName: null, nativeLabel: '北岸原名' });
      for (const selected of [{ kind: 'operationId', operationId: record.operationId },
        { kind: 'submissionKey', submissionKey: record.submissionKey }]) {
        const answer = await readOperation(selected);
        assert.notEqual(answer.isError, true);
        assert.deepEqual(answer.structuredContent.selector, selected);
        assert.equal(answer.structuredContent.result.access, 'offlineLease');
        assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'objectNameFound', record });
      }
      await rejectBadCheckpoint(bad => { bad.objectNameRecords[0].receipt.readback.customName = '别名'; });
      await rejectBadCheckpoint(bad => { bad.objectNameRecords[0].terminalSequence = bad.saveRecords[0].terminalSequence; });
    }
    if (includeLoadReason) {
      const [reason] = document.loadReasons;
      const rejected = checkpoint.records.find(record => record.terminalSequence === reason.terminalSequence);
      assert.equal(reason.reasonCode, 'LOAD_VERSION_MISMATCH');
      assert.equal(rejected.mayHaveApplied, false);
      assert.equal(document.taskResumeProofs.length, 1);
      for (const selected of [{ kind: 'operationId', operationId: rejected.operationId },
        { kind: 'submissionKey', submissionKey: rejected.submissionKey }]) {
        const answer = await readOperation(selected);
        assert.notEqual(answer.isError, true);
        assert.equal(answer.structuredContent.result.access, 'offlineLease');
        assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'found', record: rejected, reasonCode: 'LOAD_VERSION_MISMATCH' });
      }
      await rejectBadCheckpoint(bad => { bad.loadReasons[0].terminalSequence = bad.saveRecords[0].terminalSequence; });
      await rejectBadCheckpoint(bad => { bad.loadReasons.push(bad.loadReasons[0]); });
    }
    if (includeExit) {
      const [exit] = document.gameExitRecords;
      assert.equal(document.gameExitRecords.length, 1);
      assert.deepEqual(exit.target, { saveOperationId: null });
      assert.deepEqual(exit.nativeHost, exitHost);
      assert.deepEqual(exit.receipt, { submissionKnowledge: 'submitted', reasonCode: 'GAME_EXIT_REQUESTED' });
      const byExitId = { kind: 'operationId', operationId: exit.operationId };
      const byExitKey = { kind: 'submissionKey', submissionKey: exit.submissionKey };
      const checkExit = async (selected, record, processObservation) => {
        const answer = await readOperation(selected);
        assert.notEqual(answer.isError, true);
        assert.deepEqual(answer.structuredContent.selector, selected);
        assert.equal(answer.structuredContent.result.access, 'offlineLease');
        assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'gameExitFound', record, processObservation });
      };
      await checkExit(byExitId, exit, { state: 'alive', exitCode: null });
      exitProbe.stdin.write('exit\n');
      assert.equal((await within(exitProbeLines.next())).value, 'exited');
      await checkExit(byExitKey, exit, { state: 'exited', exitCode: 23 });
      await withChangedCheckpoint(bad => {
        bad.gameExitRecords[0].nativeHost.creationTime = (BigInt(exitHost.creationTime) + 1n).toString();
      }, async bad => checkExit(byExitKey, bad.gameExitRecords[0], { state: 'gone', exitCode: null }));
      exitProbe.stdin.end();
      assert.deepEqual(await within(exitProbeClosed), [0, null]);
      await rejectBadCheckpoint(bad => { bad.gameExitRecords[0].nativeHost = null; });
      await rejectBadCheckpoint(bad => { bad.gameExitRecords[0].terminalSequence = bad.saveRecords[0].terminalSequence; });
      await rejectBadCheckpoint(bad => { bad.gameExitRecords[0].target.saveOperationId = bad.saveRecords[0].operationId; });
    }
    if (includeAutosave) {
      assert.equal(document.autosaveRecords.length, 2);
      for (const settings of document.autosaveRecords) {
        for (const selected of [{ kind: 'operationId', operationId: settings.operationId }, { kind: 'submissionKey', submissionKey: settings.submissionKey }]) {
          const answer = await readOperation(selected);
          assert.notEqual(answer.isError, true);
          assert.deepEqual(answer.structuredContent.selector, selected);
          assert.equal(answer.structuredContent.result.access, 'offlineLease');
          assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'autosaveFound', record: settings });
        }
      }
    }
    if (includeSimulation) {
      const [pause] = document.simulationRecords;
      assert.equal(document.simulationRecords.length, 1);
      assert.equal(pause.receipt.selectedSpeed, 0);
      for (const selected of [{ kind: 'operationId', operationId: pause.operationId }, { kind: 'submissionKey', submissionKey: pause.submissionKey }]) {
        const answer = await readOperation(selected);
        assert.notEqual(answer.isError, true);
        assert.deepEqual(answer.structuredContent.selector, selected);
        assert.equal(answer.structuredContent.result.access, 'offlineLease');
        assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'simulationFound', record: pause });
      }
      await rejectBadCheckpoint(bad => { bad.simulationRecords[0].receipt.selectedSpeed = 2; });
    }
    if (includeAdvance) {
      const [advance] = document.advanceRecords;
      assert.equal(document.advanceRecords.length, 1);
      assert.equal(advance.receipt.reasonCode, 'SIMULATION_ADVANCE_CANCELLED');
      assert.equal((advance.receipt.evidence.endFrame - advance.receipt.evidence.startFrame) >>> 0, 16);
      for (const selected of [{ kind: 'operationId', operationId: advance.operationId }, { kind: 'submissionKey', submissionKey: advance.submissionKey }]) {
        const answer = await readOperation(selected);
        assert.notEqual(answer.isError, true);
        assert.deepEqual(answer.structuredContent.selector, selected);
        assert.equal(answer.structuredContent.result.access, 'offlineLease');
        assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'simulationAdvanceFound', record: advance });
      }
      await rejectBadCheckpoint(bad => { bad.advanceRecords[0].receipt.evidence.endFrame = 18; });
    }
    if (includeMilestone) {
      const [milestone] = document.milestoneRecords;
      assert.equal(document.milestoneRecords.length, 1);
      assert.equal(milestone.receipt.closed, true);
      assert.deepEqual(milestone.target, { index: 3, entityIndex: 12, entityVersion: 8 });
      for (const selected of [{ kind: 'operationId', operationId: milestone.operationId },
        { kind: 'submissionKey', submissionKey: milestone.submissionKey }]) {
        const answer = await readOperation(selected);
        assert.notEqual(answer.isError, true);
        assert.deepEqual(answer.structuredContent.selector, selected);
        assert.equal(answer.structuredContent.result.access, 'offlineLease');
        assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'milestoneCloseFound', record: milestone });
      }
      await rejectBadCheckpoint(bad => { bad.milestoneRecords[0].receipt.submissionKnowledge = 'notSubmitted'; });
    }
    if (includeDevelopment) {
      const [unlock] = document.developmentRecords;
      assert.equal(document.developmentRecords.length, 1);
      assert.deepEqual(unlock.target, { entityIndex: 39, entityVersion: 7, expectedPointCost: 3 });
      assert.deepEqual(unlock.receipt.points, { before: 9, after: 6 });
      assert.equal(unlock.receipt.unlocked, true);
      for (const selected of [{ kind: 'operationId', operationId: unlock.operationId },
        { kind: 'submissionKey', submissionKey: unlock.submissionKey }]) {
        const answer = await readOperation(selected);
        assert.notEqual(answer.isError, true);
        assert.deepEqual(answer.structuredContent.selector, selected);
        assert.equal(answer.structuredContent.result.access, 'offlineLease');
        assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'developmentUnlockFound', record: unlock });
      }
      await rejectBadCheckpoint(bad => { bad.developmentRecords[0].receipt.points.after = 7; });
    }
    if (includeLandPurchase) {
      const [land] = document.landPurchaseRecords;
      assert.equal(document.landPurchaseRecords.length, 1);
      assert.deepEqual(land.target, { selectionFingerprint: 'e'.repeat(64), tileCount: 2, expectedCost: 1200, expectedUpkeepChange: -13 });
      assert.deepEqual(land.receipt.evidence, { cashBefore: 9000, cashAfter: 7800, permitsBefore: 3, permitsAfter: 1, ownedTiles: 2 });
      assert.equal(land.receipt.purchased, true);
      for (const selected of [{ kind: 'operationId', operationId: land.operationId },
        { kind: 'submissionKey', submissionKey: land.submissionKey }]) {
        const answer = await readOperation(selected);
        assert.notEqual(answer.isError, true);
        assert.deepEqual(answer.structuredContent.selector, selected);
        assert.equal(answer.structuredContent.result.access, 'offlineLease');
        assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'landPurchaseFound', record: land });
      }
      await rejectBadCheckpoint(bad => { bad.landPurchaseRecords[0].receipt.evidence.permitsAfter = 2; });
      await rejectBadCheckpoint(bad => { bad.landPurchaseRecords[0].target.selectionFingerprint = 'E'.repeat(64); });
    }
    const read = args => within(client.callTool({ name: 'skylines_task_stop_decision_get', arguments: args }));
    const found = await read({ ...selector, source: 'history' });
    assert.notEqual(found.isError, true);
    assert.deepEqual(found.structuredContent.selector, selector);
    const body = found.structuredContent.result;
    assert.equal(body.kind, 'history'); assert.equal(body.access, 'offlineLease'); assert.equal(body.integrity, 'sha256Verified');
    assert.deepEqual(body.source, ready.source); assert.equal(body.lookup.kind, 'found');
    assert.deepEqual(body.lookup.receipt.decision, row.entry.decision);
    assert.equal(body.lookup.receipt.sequence, row.sequence);
    assert.equal(body.lookup.receipt.controlVersion, row.entry.controlVersion);
    assert.deepEqual(JSON.parse(found.content.find(value => value.type === 'text').text), found.structuredContent);
    const missing = await read({ taskId: selector.taskId, expectedControlVersion: 2, source: 'history' });
    assert.equal(missing.structuredContent.result.lookup.reason, 'HISTORY_NOT_COVERED');
    const live = await read(selector);
    assert.equal(live.isError, true); assert.equal(live.structuredContent.error.source, 'live');
    assert.deepEqual(live.structuredContent.error.taskSelector, selector);
    const again = await read({ ...selector, source: 'history' });
    assert.deepEqual(again.structuredContent.result.lookup.receipt.decision, row.entry.decision);
    assert.deepEqual(await fingerprint(), baseline, 'public reads and failed live discovery do not rewrite the actual Mixed writer files');
    if (includeSave) {
      const save = document.saveRecords[0];
      assert.equal(save.receipt.artifact.sha256, 'a'.repeat(64));
      assert.equal(save.submissionKey.requestId, 'explicit-save');
      assert.ok(includeLoadReason ? save.terminalSequence < row.sequence : save.terminalSequence > row.sequence);
      for (const selected of [{ kind: 'operationId', operationId: save.operationId }, { kind: 'submissionKey', submissionKey: save.submissionKey }]) {
        const answer = await readOperation(selected);
        assert.notEqual(answer.isError, true);
        assert.deepEqual(answer.structuredContent.selector, selected);
        assert.equal(answer.structuredContent.result.access, 'offlineLease');
        assert.deepEqual(answer.structuredContent.result.lookup, { kind: 'saveFound', record: save });
      }
      await rejectBadCheckpoint(bad => { bad.saveRecords[0].target.maximumBytes = save.receipt.artifact.bytes - 1; });
    }
    async function rejectBadCheckpoint(change) {
      await withChangedCheckpoint(change, async () => {
        const corrupt = await readOperation(operationId);
        assert.equal(corrupt.isError, true, 'Native validates all retained proofs before selecting an earlier load');
        assert.equal(corrupt.structuredContent.error.code, 'INVALID_HISTORY_SOURCE');
      });
    }
    async function withChangedCheckpoint(change, verify) {
      const bad = structuredClone(document);
      change(bad);
      const payload = Buffer.from(JSON.stringify(bad), 'utf8');
      const header = Buffer.from(bytes.subarray(0, 12));
      header.writeUInt32LE(payload.length, 8);
      const frame = Buffer.concat([header, payload]);
      const checkpointPath = join(directory, 'connection/operations.history');
      await writeFile(checkpointPath, Buffer.concat([frame, Buffer.from(hash(frame), 'hex')]));
      try { await verify(bad); }
      finally { await writeFile(checkpointPath, bytes); }
      assert.deepEqual(await fingerprint(), baseline);
    }
    const authPath = join(directory, 'connection/authorization.json');
    const authorization = JSON.parse(await readFile(authPath, 'utf8'));
    authorization.recordRevision++; authorization.profiles[0].scopeMask = 0;
    await writeFile(authPath, JSON.stringify(authorization));
    const deniedBaseline = await fingerprint();
    const denied = await read({ ...selector, source: 'history' });
    assert.equal(denied.isError, true); assert.equal(denied.structuredContent.error.source, 'history');
    assert.deepEqual(denied.structuredContent.error.taskSelector, selector);
    const deniedOperation = await readOperation(operationId);
    assert.equal(deniedOperation.isError, true);
    assert.equal(deniedOperation.structuredContent.error.code, 'UNAUTHORIZED');
    assert.deepEqual(deniedOperation.structuredContent.error.selector, operationId);
    assert.deepEqual(await fingerprint(), deniedBaseline, 'History denial neither repairs nor replays the original journal/history');
  } finally {
    try {
      if (client) await client.close();
    }
    finally {
      try {
        if (exitProbe) { exitProbe.stdin.end(); await within(exitProbeClosed); }
      } finally { cleanup({ directory }); }
    }
  }
});

test('正式 Launcher 固定 HTTP 端口及退出回查，原端点收尾后交接，空闲撤权立即释放', { timeout: 48000 }, async () => {
  const f = await fixture(true);
  const token = randomBytes(32).toString('hex'), bearer = randomBytes(32).toString('hex');
  const profile = 'HTTP.FullChain';
  const probes = [];
  async function startProbe(initialize) {
    const probe = spawn(runtimeProbe, ['--serve'],
      { windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'] });
    const closed = once(probe, 'close');
    probes.push({ probe, closed });
    const lines = createInterface({ input: probe.stdout })[Symbol.asyncIterator]();
    let errors = 0;
    let diagnostics = '';
    probe.stderr.setEncoding('utf8');
    probe.stderr.on('data', chunk => { errors += Buffer.byteLength(chunk); diagnostics = (diagnostics + chunk).slice(0, 4096); });
    async function command(value, responseDeadline = 5000) {
      const line = typeof value === 'string' ? value : JSON.stringify(value);
      await new Promise((resolveWrite, reject) => probe.stdin.write(`${line}\n`, error => error ? reject(error) : resolveWrite()));
      const next = await within(lines.next(), responseDeadline);
      if (next.done) {
        const [code, signal] = await within(closed);
        const facts = diagnostics.split(/\r?\n/).filter(message =>
          /^(?:Runtime probe failed: [a-z-]+:[A-Za-z0-9]+Exception|IO HRESULT: 0x[A-F0-9]{8}|Native error code: [0-9]+|Stage method: [A-Za-z0-9_<>.]+)$/.test(message));
        throw new Error(`Runtime probe exited during a command (${code ?? signal}). ${facts.join(' ')}`);
      }
      assert.ok(!next.value.includes(token) && !next.value.includes(bearer), 'runtime fixture output must omit credentials');
      return JSON.parse(next.value);
    }
    const ready = await command({ privateDirectory: join(f.directory, 'connection'), environmentId: f.environment,
      coreManifestSha256: f.manifestSha256, profileId: profile, internalToken: token, externalHttpToken: bearer,
      initialize, operationProbe: true, exitProbe: initialize, deadlineMilliseconds: 5000 }, 10000);
    assert.equal(ready.kind, 'ready');
    return { command, ready, closed, get errors() { return errors; } };
  }
  const children = [];
  function launch(port, selected = profile) {
    const child = spawn(launcher, ['--profile', selected, '--environment', f.environment, '--http-port', String(port)],
      { windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
    let printed = 0;
    for (const output of [child.stdout, child.stderr]) output.on('data', chunk => { printed += chunk.length; });
    const closed = once(child, 'close').then(result => {
      assert.equal(printed, 0, 'HTTP launcher must not print credentials, paths or protocol data');
      return result;
    });
    void closed.catch(() => {});
    children.push({ child, closed });
    return { child, closed };
  }
  let falseProbe = false;
  const conflict = createServer((request, response) => {
    const proof = request.headers['skylineslink-drain'];
    falseProbe = typeof proof === 'string' && request.headers.authorization === undefined
      && !JSON.stringify(request.headers).includes(bearer) && !JSON.stringify(request.headers).includes(token);
    response.writeHead(200, { 'skylineslink-drain': `1.${'0'.repeat(64)}`, Connection: 'close' }).end();
  });
  const client = new Client({ name: 'production-http-test', version: '1' }, { capabilities: {} });
  const nextClient = new Client({ name: 'fixed-port-handoff-test', version: '1' }, { capabilities: {} });
  let stage = 'initial runtime probe startup';
  try {
    const first = await startProbe(true);
    const { command, ready } = first;
    await new Promise((listen, fail) => { conflict.once('error', fail); conflict.listen(0, '127.0.0.1', listen); });
    const port = conflict.address().port;
    const url = new URL(`http://127.0.0.1:${port}/mcp`);
    stage = 'invalid fixed port';
    assert.deepEqual(await within(launch(0).closed), [1, null]);
    stage = 'missing profile at occupied port';
    assert.deepEqual(await within(launch(port, 'Missing').closed), [6, null]);
    stage = 'foreign endpoint at occupied port';
    assert.deepEqual(await within(launch(port).closed), [5, null]);
    assert.equal(falseProbe, true);
    assert.equal(conflict.listening, true);
    await new Promise(resolveClose => conflict.close(resolveClose));
    stage = 'fixed port listening';
    const live = launch(port);
    let listening = false;
    const listenDeadline = performance.now() + 10000;
    while (performance.now() < listenDeadline) {
      const response = await fetch(url, { signal: AbortSignal.timeout(300) }).catch(() => undefined);
      if (response) { assert.equal(response.status, 401); await response.arrayBuffer(); listening = true; break; }
      await sleep(80);
    }
    assert.equal(listening, true);
    stage = 'fixed port authorization';
    const internal = await fetch(url, { headers: { authorization: `Bearer ${token}` } });
    assert.equal(internal.status, 401); await internal.arrayBuffer();
    const foreignOrigin = await fetch(url, { headers: { authorization: `Bearer ${bearer}`, origin: 'https://fixture.example' } });
    assert.equal(foreignOrigin.status, 403); await foreignOrigin.arrayBuffer();
    const transport = () => new StreamableHTTPClientTransport(url, { requestInit: { headers: { authorization: `Bearer ${bearer}` } } });
    await within(client.connect(transport()));
    assert.deepEqual((await client.listTools()).tools.map(tool => tool.name).sort(), productToolNames);
    stage = 'unrelated profile update';
    assert.equal((await command('unrelated-grant')).kind, 'unrelated-grant');
    const online = await client.callTool({ name: 'skylines_context', arguments: {} });
    assert.equal(online.structuredContent.instanceId, ready.instanceId);
    const launchRequestId = randomBytes(16).toString('hex');
    const presentation = await client.callTool({ name: 'skylines_game_launch_release', arguments: { requestId: launchRequestId } });
    assert.notEqual(presentation.isError, true);
    assert.deepEqual(presentation.structuredContent, { requestId: launchRequestId, status: 'unavailable' });
    const observed = await client.callTool({ name: 'skylines_game_launch_presentation_get', arguments: { requestId: launchRequestId } });
    assert.notEqual(observed.isError, true);
    assert.deepEqual([observed.structuredContent.requestId, observed.structuredContent.stage,
      observed.structuredContent.sampledAtUnixMs, observed.structuredContent.windowHidden],
    [launchRequestId, 'unavailable', null, null]);
    assert.equal((await command('metrics')).authenticated, 1);
    const key = await command({ command: 'context' });
    const submissionKey = { writeContextId: key.writeContextId, requestId: 'http-quit' };
    stage = 'first instance exit and history';
    const accepted = await client.callTool({ name: 'skylines_game_exit', arguments: { submissionKey, saveOperationId: null } });
    assert.notEqual(accepted.isError, true);
    const started = performance.now();
    const stopped = await command({ command: 'finish-game-exit', operationId: accepted.structuredContent.operationId });
    assert.equal(stopped.kind, 'stopped'); assert.equal(stopped.authenticated, 0);
    assert.equal(stopped.ownedPayloadCount, 0); assert.equal(stopped.ownedPayloadCapacity, 0);
    assert.deepEqual(await within(first.closed), [23, null]); assert.equal(first.errors, 0);
    assert.equal(stopped.exitInPublishedHistory, true, `Exit checkpoint sequence ${stopped.publishedThroughSequence}, failures ${stopped.publicationFailures}, last ${stopped.publicationFailureCode}`);
    const selector = { kind: 'submissionKey', submissionKey };
    const history = await client.callTool({ name: 'skylines_operation_get', arguments: { selector, source: 'history' } });
    assert.notEqual(history.isError, true);
    const resolved = history.structuredContent.result;
    const launchId = randomBytes(16).toString('hex');
    const launchReceipt = await client.callTool({ name: 'skylines_game_launch_get', arguments: { requestId: launchId } });
    assert.deepEqual(launchReceipt.structuredContent, { requestId: launchId, result: { kind: 'no-receipt' } });
    const launchDuringDrain = await client.callTool({ name: 'skylines_game_launch',
      arguments: { requestId: launchId, hideWindow: false, lowPower: true } });
    assert.equal(launchDuringDrain.structuredContent.error.code, 'HOST_DRAINING');
    assert.equal(resolved.access, 'offlineLease');
    assert.equal(resolved.lookup.kind, 'gameExitFound', `Offline lookup reason ${resolved.lookup.reason ?? 'none'}`);
    assert.equal(resolved.lookup.record.operationId, accepted.structuredContent.operationId);
    assert.deepEqual(resolved.lookup.processObservation, { state: 'exited', exitCode: 23 });
    stage = 'same-port handoff';
    const next = await startProbe(false);
    assert.notEqual(next.ready.instanceId, ready.instanceId);
    assert.ok(next.ready.authorityEpoch > ready.authorityEpoch);
    const successor = launch(port);
    let authenticated = 0;
    for (let i = 0; i < 30 && authenticated === 0; i++) {
      await sleep(100);
      authenticated = (await next.command('metrics')).authenticated;
    }
    assert.equal(authenticated, 1);
    await sleep(250);
    assert.equal(successor.child.exitCode, null);
    assert.equal(live.child.exitCode, null);
    const draining = await client.callTool({ name: 'skylines_context', arguments: {} });
    assert.equal(draining.structuredContent.error.code, 'HOST_DRAINING');
    assert.deepEqual(await within(live.closed, 17000), [0, null]);
    assert.ok(performance.now() - started >= 14_500);
    assert.ok(performance.now() - started < 17_000);
    await within(nextClient.connect(transport()));
    assert.equal((await nextClient.callTool({ name: 'skylines_context', arguments: {} })).structuredContent.instanceId, next.ready.instanceId);
    stage = 'idle authorization release';
    assert.equal((await next.command('disable-http')).kind, 'http-disabled');
    assert.deepEqual(await within(successor.closed, 5000), [0, null]);
    assert.equal((await next.command('metrics')).authenticated, 0);
    assert.deepEqual(await within(launch(port).closed), [6, null]);
    await assert.rejects(fetch(url));
    assert.equal((await next.command('stop')).kind, 'stopped');
    assert.deepEqual(await within(next.closed), [0, null]); assert.equal(next.errors, 0);
  } catch (error) {
    throw new Error(`HTTP fixture failed during ${stage}.`, { cause: error });
  } finally {
    try { await Promise.all([client.close(), nextClient.close()]); }
    finally {
      if (conflict.listening) await new Promise(resolveClose => conflict.close(resolveClose));
      for (const { child, closed } of children) { if (child.exitCode === null && child.signalCode === null) child.kill(); await within(closed); }
      for (const { probe, closed } of probes) {
        probe.stdin.end();
        if (probe.exitCode === null && probe.signalCode === null) probe.kill();
        await within(closed);
      }
      cleanup(f);
    }
  }
});

test('完整MCP历史：原生退出请求前持有进程，断开后同会话回查原退出码', { timeout: 30000 }, async () => {
  const f = await fixture(true);
  const token = randomBytes(32).toString('hex');
  const probe = spawn(runtimeProbe, ['--serve'], { windowsHide: true, stdio: 'pipe' });
  const streams = [probe.stdin, probe.stdout, probe.stderr];
  const streamClose = streams.map(stream => new Promise(resolveClose => stream.once('close', resolveClose)));
  const probeClose = new Promise(resolveClose => probe.once('close', (code, signal) => resolveClose({ code, signal })));
  const allClosed = Promise.all([probeClose, ...streamClose]);
  const lines = createInterface({ input: probe.stdout, crlfDelay: Infinity });
  const iterator = lines[Symbol.asyncIterator]();
  let runtimeFailure, stdoutBytes = 0, stderrBytes = 0, stopped = false;
  const fail = error => { runtimeFailure ??= error; if (probe.exitCode === null && probe.signalCode === null) probe.kill(); };
  for (const stream of streams) stream.on('error', () => fail(new Error('Runtime history fixture stream failed.')));
  probe.on('error', () => fail(new Error('Runtime history fixture failed to start.')));
  probe.stdout.on('data', chunk => { stdoutBytes += chunk.length; if (stdoutBytes > 65536) fail(new Error('Runtime history output bound exceeded.')); });
  probe.stderr.on('data', chunk => { stderrBytes += chunk.length; if (stderrBytes > 4096) fail(new Error('Runtime history diagnostic bound exceeded.')); });
  const read = async (starting = false) => {
    const line = await within(iterator.next(), starting ? 10000 : 5000).catch(error => {
      throw new Error(starting ? 'Runtime history fixture startup timed out.' : 'Runtime history fixture response timed out.', { cause: error });
    });
    if (runtimeFailure) throw runtimeFailure;
    if (line.done || line.value.includes(token)) throw new Error('Runtime history response unavailable or exposed a synthetic credential.');
    return JSON.parse(line.value);
  };
  const command = async (value, starting = false) => {
    const line = typeof value === 'string' ? value : JSON.stringify(value);
    await new Promise((resolveWrite, reject) => probe.stdin.write(`${line}\n`, error => error ? reject(error) : resolveWrite()));
    return read(starting);
  };
  const clients = [], transports = [];
  const connect = async () => {
    const transport = historyLauncherTransport(f); transports.push(transport);
    const client = new Client({ name: 'full-history-chain', version: '1' }, { capabilities: {}, versionNegotiation: { mode: { pin: '2026-07-28' } } });
    clients.push(client); await within(client.connect(transport)); return client;
  };
  const call = async (client, name, args) => {
    const result = await within(client.callTool({ name, arguments: args }));
    if (JSON.stringify(result).includes(token)) throw new Error('MCP result exposed a synthetic credential.');
    assert.deepEqual(JSON.parse(result.content[0].text), result.structuredContent); return result;
  };
  try {
    const ready = await command({ privateDirectory: join(f.directory, 'connection'), environmentId: f.environment,
      coreManifestSha256: f.manifestSha256, profileId: 'History.FullChain', internalToken: token, externalHttpToken: null,
      initialize: true, operationProbe: true, exitProbe: true, deadlineMilliseconds: 5000 }, true);
    assert.equal(ready.kind, 'ready');
    const client = await connect();
    assert.deepEqual((await client.listTools()).tools.map(tool => tool.name).sort(), productToolNames);
    const context = await call(client, 'skylines_context', {}); assert.notEqual(context.isError, true);
    assert.equal(context.structuredContent.instanceId, ready.instanceId);
    const launchRequestId = randomBytes(16).toString('hex');
    const presentation = await call(client, 'skylines_game_launch_release', { requestId: launchRequestId });
    assert.notEqual(presentation.isError, true);
    assert.deepEqual(presentation.structuredContent, { requestId: launchRequestId, status: 'unavailable' });
    const writeContext = await command({ command: 'context' }); assert.equal(writeContext.kind, 'write-context');
    const key = { writeContextId: writeContext.writeContextId, requestId: '完整MCP历史/😀' };
    const accepted = await command({ command: 'submit', ...key }); assert.equal(accepted.kind, 'accepted');
    const selector = { kind: 'submissionKey', submissionKey: key };
    const live = await call(client, 'skylines_operation_get', { selector, source: 'live' }); assert.notEqual(live.isError, true);
    assert.equal(live.structuredContent.result.kind, 'live'); assert.equal(live.structuredContent.result.lookup.kind, 'found');
    assert.equal(live.structuredContent.result.lookup.operationId, accepted.operationId);
    assert.equal(live.structuredContent.result.lookup.state, 'queued'); assert.equal(live.structuredContent.result.lookup.mayHaveApplied, false);
    const active = await call(client, 'skylines_operation_get', { selector, source: 'history' }); assert.notEqual(active.isError, true);
    assert.equal(active.structuredContent.result.kind, 'history'); assert.equal(active.structuredContent.result.access, 'activeAuthority');
    assert.deepEqual(active.structuredContent.result.lookup, { kind: 'unavailable', reason: 'HISTORY_NOT_COVERED' });
    assert.equal(active.structuredContent.result.source.kind, 'mixed');
    assert.equal(active.structuredContent.result.source.checkpoint.producerInstanceId, ready.instanceId);

    const loaded = await command('load-generation'); assert.equal(loaded.kind, 'loaded');
    const origin = { instanceId: ready.instanceId, generation: String(loaded.generation), cityId: null };
    const issued = await call(client, 'skylines_task_context_issue', { instanceId: origin.instanceId, generation: origin.generation });
    assert.notEqual(issued.isError, true);
    const submissionKey = { writeContextId: issued.structuredContent.writeContextId, requestId: 'task-create-history/😀' };
    const constraintsText = Array.from({ length: 6 }, () => '\u0001'.repeat(256));
    const created = await call(client, 'skylines_task_create', { submissionKey,
      goal: { kind: 'statedIntent', title: 'Scoped goal', requestText: '😀🚆待验证', constraintsText, acceptanceText: [] } });
    assert.notEqual(created.isError, true);
    assert.ok(['pending', 'found'].includes(created.structuredContent.lookup.kind));
    const taskId = created.structuredContent.lookup.taskId;
    const activeTask = async () => call(client, 'skylines_task_create_get', { submissionKey, source: 'history' });
    let taskHistory = await activeTask();
    for (let i = 0; i < 40 && taskHistory.structuredContent.result?.lookup.kind === 'unavailable'; i++) {
      await new Promise(resolve => setTimeout(resolve, 20));
      taskHistory = await activeTask();
    }
    assert.notEqual(taskHistory.isError, true);
    assert.deepEqual(taskHistory.structuredContent.submissionKey, submissionKey);
    const activeDecision = taskHistory.structuredContent.result;
    assert.equal(activeDecision.access, 'activeAuthority');
    assert.equal(activeDecision.lookup.kind, 'found');
    const receipt = activeDecision.lookup.receipt;
    assert.equal(receipt.taskId, taskId); assert.equal(receipt.decisionKind, 'create');
    assert.equal(receipt.controlVersion, 1); assert.deepEqual(receipt.decision.submissionKey, submissionKey);
    assert.deepEqual(receipt.decision.source, { ...origin, gameState: 'ready' });

    const readGoal = async (goalSelector, source) => call(client, 'skylines_task_goal_get', {
      selector: goalSelector, ...(source === undefined ? {} : { source }),
    });
    const pageSelector = { taskId, goalRevision: 1, section: 'requestText', offset: 0, limit: 2 };
    const firstPage = await readGoal(pageSelector);
    assert.notEqual(firstPage.isError, true); assert.deepEqual(firstPage.structuredContent.selector, pageSelector);
    assert.deepEqual(firstPage.structuredContent.source, { kind: 'live', instanceId: ready.instanceId });
    const first = firstPage.structuredContent.result;
    assert.deepEqual(first, { kind: 'text', text: '😀🚆', nextOffset: 2, durability: 'durable',
      journal: { storeId: activeDecision.source.storeId, sequence: receipt.sequence } });
    const revisionKey = { ...submissionKey, requestId: 'revise-goal-history' };
    const revision = await call(client, 'skylines_task_goal_revise', { taskId, submissionKey: revisionKey,
      expectedGoalRevision: 1, expectedControlVersion: 1,
      goal: { kind: 'statedIntent', title: 'Revised scope', requestText: 'Published second revision', constraintsText: [], acceptanceText: [] } });
    assert.notEqual(revision.isError, true);
    assert.deepEqual(revision.structuredContent.submissionKey, revisionKey);
    assert.equal(revision.structuredContent.result.kind, 'live');
    assert.ok(['found', 'pending'].includes(revision.structuredContent.result.lookup.kind));
    const readDecision = (key, source = 'history') => call(client, 'skylines_task_goal_revise_get', { submissionKey: key, source });
    let publishedRevision = await readDecision(revisionKey);
    for (let i = 0; i < 40 && publishedRevision.structuredContent.result?.lookup.kind === 'unavailable'; i++) {
      await new Promise(resolve => setTimeout(resolve, 20));
      publishedRevision = await readDecision(revisionKey);
    }
    assert.notEqual(publishedRevision.isError, true);
    const activeRevision = publishedRevision.structuredContent.result;
    assert.equal(activeRevision.access, 'activeAuthority'); assert.equal(activeRevision.lookup.kind, 'found');
    const revisionReceipt = activeRevision.lookup.receipt;
    assert.equal(revisionReceipt.taskId, taskId); assert.equal(revisionReceipt.goalRevision, 2);
    assert.equal(revisionReceipt.controlVersion, 1); assert.equal(revisionReceipt.decisionKind, 'reviseGoal');
    assert.deepEqual(revisionReceipt.decision.submissionKey, revisionKey);
    assert.deepEqual(revisionReceipt.decision.source, { ...origin, gameState: 'ready' });
    const nextPage = await readGoal({ ...pageSelector, offset: first.nextOffset });
    assert.deepEqual(nextPage.structuredContent.result, { ...first, text: '待验', nextOffset: 4 });
    const revisedPage = await readGoal({ ...pageSelector, goalRevision: 2, section: 'title', limit: 16 });
    assert.equal(revisedPage.structuredContent.result.text, 'Revised scope');
    const itemSelector = { ...pageSelector, section: 'constraintsText', limit: 4 };
    const itemPage = await readGoal(itemSelector);
    assert.deepEqual(itemPage.structuredContent.result, { kind: 'items', items: constraintsText.slice(0, 4), nextOffset: 4,
      journal: first.journal, durability: 'durable' });
    const invalidPage = await readGoal({ ...itemSelector, limit: 5 });
    assert.equal(invalidPage.isError, true); assert.equal(invalidPage.structuredContent.error.code, 'INVALID_ARGUMENT');
    const publishedGoal = await readGoal(pageSelector, 'history');
    assert.equal(publishedGoal.structuredContent.source.access, 'activeAuthority');
    assert.deepEqual(publishedGoal.structuredContent.result, first);

    const exitKey = { ...submissionKey, requestId: 'original-game-exit' };
    const exitSelector = { kind: 'submissionKey', submissionKey: exitKey };
    const acceptedExit = await call(client, 'skylines_game_exit', { submissionKey: exitKey, saveOperationId: null });
    assert.notEqual(acceptedExit.isError, true);
    assert.deepEqual(acceptedExit.structuredContent.submissionKey, exitKey);
    const exitId = acceptedExit.structuredContent.operationId;
    const reply = await command({ command: 'finish-game-exit', operationId: exitId }); assert.equal(reply.kind, 'stopped');
    probe.stdin.end();
    assert.equal(reply.connected, 0); assert.equal(reply.authenticated, 0);
    assert.equal(reply.ownedPayloadCount, 0); assert.equal(reply.ownedPayloadCapacity, 0);
    const [exit] = await within(allClosed, 5000);
    if (runtimeFailure) throw runtimeFailure;
    assert.equal(exit.code, 23); assert.equal(exit.signal, null); assert.equal(stderrBytes, 0); stopped = true;
    const nextClient = await connect();
    const exitHistory = (owner, selector = exitSelector) => call(owner, 'skylines_operation_get', { selector, source: 'history' });
    let fresh;
    for (let attempt = 0; attempt < 10; attempt++) {
      fresh = await exitHistory(nextClient);
      assert.notEqual(fresh.isError, true);
      if (fresh.structuredContent.result.lookup.processObservation.state === 'gone') break;
      await sleep(30);
    }
    const exitRecord = fresh.structuredContent.result.lookup.record;
    assert.equal(exitRecord.operationId, exitId);
    assert.equal(exitRecord.nativeHost.processId, ready.processId);
    assert.deepEqual(fresh.structuredContent.result.lookup.processObservation, { state: 'gone', exitCode: null });
    for (const selected of [exitSelector, { kind: 'operationId', operationId: exitId }]) {
      const retained = await exitHistory(client, selected);
      assert.notEqual(retained.isError, true);
      assert.equal(retained.structuredContent.result.access, 'offlineLease');
      assert.deepEqual(retained.structuredContent.result.lookup, { kind: 'gameExitFound', record: exitRecord,
        processObservation: { state: 'exited', exitCode: 23 } });
    }
    const history = await call(client, 'skylines_operation_get', { selector, source: 'history' }); assert.notEqual(history.isError, true);
    const result = history.structuredContent.result;
    assert.deepEqual(history.structuredContent.selector, selector);
    assert.equal(result.kind, 'history'); assert.equal(result.access, 'offlineLease'); assert.equal(result.lookup.kind, 'found');
    assert.equal(result.integrity, 'sha256Verified'); assert.equal(result.source.checkpoint.producerInstanceId, ready.instanceId);
    assert.equal(result.source.checkpoint.producerCoreManifestSha256, f.manifestSha256);
    const record = result.lookup.record;
    assert.equal(record.operationId, accepted.operationId); assert.deepEqual(record.submissionKey, key);
    assert.equal(record.originInstanceId, ready.instanceId); assert.equal(record.state, 'cancelled');
    assert.equal(record.mayHaveApplied, false); assert.equal(record.durability, 'durable');
    assert.equal(record.load.physicalTaskState, 'notStarted'); assert.equal(record.load.loadReturnValue, null);
    assert.equal(record.load.isObservationCurrent, false);
    const byId = await call(client, 'skylines_operation_get', { selector: { kind: 'operationId', operationId: accepted.operationId }, source: 'history' });
    assert.notEqual(byId.isError, true); assert.deepEqual(byId.structuredContent.result.source, result.source);
    assert.deepEqual(byId.structuredContent.result.lookup.record, record);
    const offlineTask = await call(client, 'skylines_task_create_get', { submissionKey, source: 'history' });
    assert.notEqual(offlineTask.isError, true);
    assert.deepEqual(offlineTask.structuredContent.submissionKey, submissionKey);
    assert.equal(offlineTask.structuredContent.result.access, 'offlineLease');
    assert.deepEqual(offlineTask.structuredContent.result.source, result.source.checkpoint);
    assert.deepEqual(offlineTask.structuredContent.result.lookup, { kind: 'found', receipt });
    const offlineRevision = await readDecision(revisionKey);
    assert.notEqual(offlineRevision.isError, true);
    assert.deepEqual(offlineRevision.structuredContent.submissionKey, revisionKey);
    assert.equal(offlineRevision.structuredContent.result.access, 'offlineLease');
    assert.deepEqual(offlineRevision.structuredContent.result.source, result.source.checkpoint);
    assert.deepEqual(offlineRevision.structuredContent.result.lookup, { kind: 'found', receipt: revisionReceipt });
    const wrongDecision = await readDecision(submissionKey);
    assert.equal(wrongDecision.isError, true);
    assert.equal(wrongDecision.structuredContent.error.code, 'COMMAND_KIND_MISMATCH');
    const savedGoal = await readGoal(pageSelector, 'history');
    assert.equal(savedGoal.structuredContent.source.access, 'offlineLease');
    assert.deepEqual(savedGoal.structuredContent.source.checkpoint, result.source.checkpoint);
    assert.deepEqual(savedGoal.structuredContent.result, first);
    const savedRevision = await readGoal(revisedPage.structuredContent.selector, 'history');
    assert.deepEqual(savedRevision.structuredContent.result, revisedPage.structuredContent.result);
    const missingGoal = await readGoal({ ...pageSelector, goalRevision: 3 }, 'history');
    assert.deepEqual(missingGoal.structuredContent.result, { kind: 'unavailable', reason: 'HISTORY_NOT_COVERED' });
    const actor = receipt.decision.actor;
    const native = async (version, query) => {
      const reader = spawn(launcher, ['--capture-history'], {
        windowsHide: true, stdio: ['overlapped', 'overlapped', 'ignore'],
      });
      const output = [];
      reader.stdout.on('data', chunk => output.push(chunk));
      const closed = once(reader, 'close');
      reader.stdin.end(JSON.stringify({ formatVersion: version, environmentId: f.environment, profileId: actor.profileId,
        expectedAuthorityEpoch: actor.authorityEpoch, expectedGrantEpoch: actor.grantEpoch,
        expectedProfileInstanceId: actor.profileInstanceId, query }));
      try { return { status: (await within(closed, 7000))[0], stdout: Buffer.concat(output).toString('utf8') }; }
      finally { if (reader.exitCode === null && reader.signalCode === null) reader.kill(); }
    };
    const retired = await native(2, { kind: 'task', taskId });
    assert.equal(retired.status, 80);
    assert.equal(retired.stdout, '');
    const goalPage = await native(3, { kind: 'taskGoal', taskId, goalRevision: 1, section: 'title', offset: 0, limit: 16 });
    assert.equal(goalPage.status, 0);
    assert.equal(JSON.parse(goalPage.stdout).result.page.text, 'Scoped goal');
    const missingKey = { ...submissionKey, requestId: 'missing-task-creation' };
    const missingTask = await call(client, 'skylines_task_create_get', { submissionKey: missingKey, source: 'history' });
    assert.notEqual(missingTask.isError, true);
    assert.deepEqual(missingTask.structuredContent.submissionKey, missingKey);
    assert.deepEqual(missingTask.structuredContent.result.lookup, { kind: 'unavailable', reason: 'HISTORY_NOT_COVERED' });
    await client.close(); await transports[0].close();
    const unavailable = await call(nextClient, 'skylines_operation_get', { selector, source: 'live' });
    assert.equal(unavailable.isError, true); assert.equal(unavailable.structuredContent.error.code, 'GAME_UNAVAILABLE');
    assert.deepEqual(unavailable.structuredContent.error.selector, selector);
    assert.equal(Object.hasOwn(unavailable.structuredContent.error, 'mayHaveApplied'), false);
    const liveTask = await call(nextClient, 'skylines_task_create_get', { submissionKey });
    assert.equal(liveTask.isError, true);
    assert.equal(liveTask.structuredContent.error.code, 'GAME_UNAVAILABLE');
    assert.equal(liveTask.structuredContent.error.source, 'live');
    assert.deepEqual(liveTask.structuredContent.error.selector, { kind: 'submissionKey', submissionKey });
    const liveGoal = await call(nextClient, 'skylines_task_goal_get', { selector: pageSelector });
    assert.equal(liveGoal.isError, true); assert.equal(liveGoal.structuredContent.error.code, 'GAME_UNAVAILABLE');
  } finally {
    const closedClients = await Promise.allSettled(clients.map(client => client.close()));
    const closedLaunchers = await Promise.allSettled(transports.map(transport => transport.close()));
    if (!stopped) { probe.stdin.end(); fail(new Error('Runtime fixture did not complete its required normal stop.')); }
    try { await within(allClosed, 5000); }
    finally { lines.close(); cleanup(f); }
    for (const result of [...closedClients, ...closedLaunchers]) if (result.status === 'rejected') throw result.reason;
  }
});

test('完整MCP保留：真实退休→官方SDK两种selector新reason，原false与显式history不混源', { timeout: 45000 }, async t => {
  const f = await fixture(true);
  const token = randomBytes(32).toString('hex');
  const probe = spawn(runtimeProbe, ['--serve', '--trace-startup'], { windowsHide: true, stdio: 'pipe' });
  const streams = [probe.stdin, probe.stdout, probe.stderr];
  const streamClose = streams.map(stream => new Promise(resolveClose => stream.once('close', resolveClose)));
  const probeClose = new Promise(resolveClose => probe.once('close', (code, signal) => resolveClose({ code, signal })));
  const allClosed = Promise.all([probeClose, ...streamClose]);
  const lines = createInterface({ input: probe.stdout, crlfDelay: Infinity });
  const iterator = lines[Symbol.asyncIterator]();
  let runtimeFailure, stdoutBytes = 0, stderrBytes = 0, stderr = '', stopped = false, client, transport;
  const fail = error => { runtimeFailure ??= error; if (probe.exitCode === null && probe.signalCode === null) probe.kill(); };
  for (const stream of streams) stream.on('error', () => fail(new Error('Runtime retention fixture stream failed.')));
  probe.on('error', () => fail(new Error('Runtime retention fixture failed to start.')));
  probe.stdout.on('data', chunk => { stdoutBytes += chunk.length; if (stdoutBytes > 65536) fail(new Error('Runtime retention output bound exceeded.')); });
  probe.stderr.on('data', chunk => {
    stderrBytes += chunk.length;
    if (stderrBytes > 4096) fail(new Error('Runtime retention diagnostic bound exceeded.'));
    else stderr += chunk.toString('utf8');
  });
  const startup = /^Probe startup: (?:entry|serve-[a-z-]+)$/;
  const read = async (stage, deadline = 8000) => {
    let line;
    try { line = await within(iterator.next(), deadline, 'net48 保留夹具 ' + stage); }
    catch (error) {
      const observed = stderr.split(/\r?\n/).filter(value => startup.test(value)).at(-1);
      throw new Error(observed ?? 'No probe startup stage was emitted.', { cause: error });
    }
    if (runtimeFailure) throw runtimeFailure;
    if (line.done || line.value.includes(token)) throw new Error('Runtime retention response unavailable or exposed a synthetic credential.');
    return JSON.parse(line.value);
  };
  const command = async value => {
    await new Promise((resolveWrite, reject) => probe.stdin.write(`${JSON.stringify(value)}\n`, error => error ? reject(error) : resolveWrite()));
    return value.command ? read(value.command) : read('启动', 12000);
  };
  const call = async (name, args) => {
    const result = await within(client.callTool({ name, arguments: args }));
    if (JSON.stringify(result).includes(token)) throw new Error('MCP retention result exposed a synthetic credential.');
    assert.deepEqual(JSON.parse(result.content[0].text), result.structuredContent); return result;
  };
  const byId = operationId => ({ kind: 'operationId', operationId });
  const byKey = key => ({ kind: 'submissionKey', submissionKey: key });
  t.after(async () => {
    try { if (client) await client.close(); if (transport) await transport.close(); }
    finally {
      if (!stopped && probe.exitCode === null && probe.signalCode === null) probe.kill();
      try { await within(allClosed, 8000, 'net48 保留夹具收尾'); }
      finally { lines.close(); cleanup(f); }
    }
  });
  const ready = await command({ privateDirectory: join(f.directory, 'connection'), environmentId: f.environment,
    coreManifestSha256: f.manifestSha256, profileId: 'History.FullChain', internalToken: token, externalHttpToken: null,
    initialize: true, operationProbe: true, deadlineMilliseconds: 5000 });
  assert.equal(ready.kind, 'ready');
  transport = historyLauncherTransport(f);
  client = new Client({ name: 'full-retention-chain', version: '1' }, { capabilities: {}, versionNegotiation: { mode: { pin: '2026-07-28' } } });
  await within(client.connect(transport));
  assert.deepEqual((await client.listTools()).tools.map(tool => tool.name).sort(), productToolNames);
  const exhausted = await command({ command: 'context' }); assert.equal(exhausted.kind, 'write-context');
  let first;
  for (let index = 0; index < 8; index++) {
    const completed = await command({ command: 'submit-complete-false', writeContextId: exhausted.writeContextId, requestId: `退休配额/😀/${index}` });
    assert.equal(completed.kind, 'completed-false'); assert.equal(completed.state, 'failed');
    assert.equal(completed.durability, 'durable'); assert.equal(completed.loadReturnValue, false);
    first ??= completed;
  }
  const current = await command({ command: 'context' }); assert.equal(current.kind, 'write-context');
  const keptKey = { writeContextId: current.writeContextId, requestId: '仍可受理/false' };
  const kept = await command({ command: 'submit-complete-false', ...keptKey }); assert.equal(kept.kind, 'completed-false');
  const originalKey = { writeContextId: first.writeContextId, requestId: first.requestId };
  const before = await call('skylines_operation_get', { selector: byId(first.operationId), source: 'live' });
  assert.notEqual(before.isError, true); assert.equal(before.structuredContent.result.kind, 'live');
  assert.equal(before.structuredContent.result.lookup.load.loadReturnValue, false);
  const retired = await command({ command: 'retire' }); assert.deepEqual(retired, { kind: 'retirement', outcome: 'Installed' });
  for (const selector of [byId(first.operationId), byKey(originalKey)]) {
    const result = await call('skylines_operation_get', { selector, source: 'live' });
    assert.notEqual(result.isError, true);
    assert.deepEqual(result.structuredContent, { selector, result: { kind: 'live', instanceId: ready.instanceId,
      lookup: { kind: 'unavailable', reason: 'RETENTION_NOT_COVERED' } } });
  }
  const known = await call('skylines_operation_get', { selector: byKey(keptKey) });
  assert.notEqual(known.isError, true); assert.equal(known.structuredContent.result.kind, 'live');
  assert.equal(known.structuredContent.result.lookup.operationId, kept.operationId);
  assert.equal(known.structuredContent.result.lookup.state, 'failed'); assert.equal(known.structuredContent.result.lookup.mayHaveApplied, true);
  assert.equal(known.structuredContent.result.lookup.durability, 'durable'); assert.equal(known.structuredContent.result.lookup.load.loadReturnValue, false);
  const missingSelector = byKey({ writeContextId: current.writeContextId, requestId: 'not-created' });
  const missing = await call('skylines_operation_get', { selector: missingSelector, source: 'live' });
  assert.notEqual(missing.isError, true); assert.equal(missing.structuredContent.result.kind, 'live');
  assert.deepEqual(missing.structuredContent.result.lookup, { kind: 'absent' });
  const history = await call('skylines_operation_get', { selector: missingSelector, source: 'history' });
  assert.notEqual(history.isError, true); assert.equal(history.structuredContent.result.kind, 'history');
  assert.equal(history.structuredContent.result.access, 'activeAuthority'); assert.deepEqual(history.structuredContent.selector, missingSelector);
  assert.deepEqual(history.structuredContent.result.lookup, { kind: 'unavailable', reason: 'HISTORY_NOT_COVERED' });
  await new Promise((resolveWrite, reject) => probe.stdin.write('revoke\n', error => error ? reject(error) : resolveWrite()));
  assert.equal((await read('撤权')).kind, 'revoked');
  const denied = await call('skylines_operation_get', { selector: byId(kept.operationId), source: 'live' });
  assert.equal(denied.isError, true); assert.equal(denied.structuredContent.error.code, 'UNAUTHORIZED');
  assert.deepEqual(denied.structuredContent.error.selector, byId(kept.operationId));
  await client.close(); await transport.close();
  probe.stdin.end('stop\n');
  const reply = await read('正常退出摘要'); assert.equal(reply.kind, 'stopped');
  assert.equal(reply.connected, 0); assert.equal(reply.authenticated, 0);
  assert.equal(reply.ownedPayloadCount, 0); assert.equal(reply.ownedPayloadCapacity, 0);
  const [exit] = await within(allClosed, 8000, 'net48 保留夹具退出并关闭流');
  if (runtimeFailure) throw runtimeFailure;
  assert.equal(exit.code, 0); assert.equal(exit.signal, null);
  assert.equal(stderr.includes(token), false, 'fixture diagnostics must not disclose credentials');
  assert.equal(stderr.split(/\r?\n/).every(line => line === '' || startup.test(line)), true);
  stopped = true;
});

test('启动器在创建Node前拒绝不支持的内部Core契约', { timeout: 20000 }, async () => {
  const f = await fixture();
  try {
    const manifest = Buffer.from(JSON.stringify({ productId: 'skylineslink', version: '0.0.1',
      sourceCommit: 'synthetic-probe', contractVersion: 'unsupported', files: f.files }));
    await writeFile(join(f.core, 'core-manifest.json'), manifest);
    await writeFile(join(f.directory, 'activation.json'), JSON.stringify({ productId: 'skylineslink',
      version: '0.0.1', coreManifestSha256: hash(manifest) }));
    assert.throws(() => execFileSync(launcher, ['--profile', 'probe', '--environment', f.environment],
      { windowsHide: true, stdio: 'pipe', timeout: 5000 }), error => error.status === 1 && error.signal === null);
    await assert.rejects(readFile(join(f.directory, 'fixture-ready.json')), { code: 'ENOENT' });
  } finally { cleanup(f); }
});

test('已核核心通过；损坏与路径穿越拒绝', { timeout: 20000 }, async () => {
  const f = await fixture();
  try {
    const result = execFileSync(setup, ['verify-core', f.core], { windowsHide: true, encoding: 'utf8' });
    assert.ok(result.includes(`${f.files.length} 个文件校验一致`));
    await writeFile(join(f.directory, 'activation.json'), JSON.stringify({ productId: 'skylineslink', version: '0.0.1', coreManifestSha256: '0'.repeat(64) }));
    assert.throws(() => execFileSync(launcher, ['--profile', 'probe', '--environment', f.environment], { windowsHide: true, stdio: 'pipe' }));
    await writeFile(join(f.core, f.hostPath), 'corrupted');
    assert.throws(() => execFileSync(setup, ['verify-core', f.core], { windowsHide: true, stdio: 'pipe' }));
    f.files[0].path = '../outside.exe';
    await writeFile(join(f.core, 'core-manifest.json'), JSON.stringify({ productId: 'skylineslink', version: '0.0.1', sourceCommit: 'synthetic-probe', contractVersion: '1', files: f.files }));
    assert.throws(() => execFileSync(setup, ['verify-core', f.core], { windowsHide: true, stdio: 'pipe' }));
  } finally { cleanup(f); }
});

for (const pipeMode of ['pipe', 'overlapped']) test(`标准流 ${pipeMode} 透明、EOF和退出码保留，正常退出回收后代`, { timeout: 20000 }, async () => {
  const f = await fixture();
  const run = start(f, { pipeMode });
  try {
    const ready = await run.ready;
    assert.deepEqual(ready.args.slice(0, 8), ['--transport', 'stdio', '--profile', 'Probe.With_Id', '--environment', f.environment, '--core-manifest-sha256', f.manifestSha256]);
    assert.deepEqual(ready.args.slice(8, 10), ['--history-reader', join(f.core, 'desktop/launcher/SkylinesLink.Launcher.exe')]);
    assert.equal(ready.args[10], '--stdio-relay');
    assert.match(ready.args[11], /^[a-f0-9]{32}$/);
    assert.equal(ready.args.length, 12);
    const bytes = Buffer.from([0, 10, 13, 0xe4, 0xb8, 0xad, 0xff]);
    run.child.stdin.end(bytes);
    assert.equal((await run.exit)[0], 23);
    assert.deepEqual(Buffer.concat(run.output), bytes);
    await requireGone(ready.pid);
    await requireGone(ready.grandchild);
  } finally {
    if (run.child.exitCode === null) { run.child.kill(); await run.exit; }
    cleanup(f);
  }
});

for (const pipeMode of ['pipe', 'overlapped']) for (const eofAfterStart of [false, true]) test(`启动器共用 relay 的真实 ${pipeMode} stdout 停读${eofAfterStart ? '后 EOF' : ''}：截止并回收`, { timeout: 20000 }, async () => {
  const f = await fixture();
  // The default probe observes the same relay's internal completion. NativeAOT
  // verification must exercise the actual supplied Launcher, whose code 74 is
  // returned only after both workers and its child have really terminated.
  const observeInternal = process.env.SKYLINESLINK_TEST_LAUNCHER === undefined;
  const run = start(f, { profile: 'Probe.SlowReader', drainOutput: false, pipeMode, relayReport: observeInternal });
  try {
    const ready = await run.ready;
    run.child.stdin.write('bounded-output\n');
    const evidence = await within((async () => {
      const deadline = performance.now() + 1200;
      while (performance.now() < deadline) {
        try { return JSON.parse(await readFile(join(f.directory, 'fixture-backpressure.json'), 'utf8')); }
        catch (error) { if (error.code !== 'ENOENT') throw error; }
        await sleep(10);
      }
      throw new Error('有限输出没有产生真实背压证据');
    })(), 1500);
    if (eofAfterStart) run.child.stdin.end();
    const [code, signal] = await within(run.exit, 10000);
    assert.equal(signal, null);
    assert.equal(code, 74, '输出超时必须返回明确的传输失败');
    assert.equal(evidence.timerExecuted, true, 'Node 事件循环不能被外侧同步 stdout 卡死');
    assert.equal(evidence.requestedBytes, 524288);
    assert.ok(evidence.pendingBytes > 0 && evidence.completedWrites < 8, '有限夹具必须真正触发在途背压');
    if (observeInternal) {
      const report = JSON.parse(await readFile(run.reportPath, 'utf8'));
      assert.equal(report.code, 74);
      assert.equal(report.cause, 'STDIO_OUTPUT_TIMEOUT');
      assert.equal(report.workersJoined, true);
      assert.equal(report.remainingBufferBytes, 0);
      assert.equal(report.childExited, true);
    }
    assert.equal(Buffer.concat(run.diagnostics).length, 0, '受控 Node 不得通过同步 stderr 另开写入旁路');
    await requireGone(ready.pid);
    await requireGone(ready.grandchild);
  } finally {
    if (run.child.exitCode === null && run.child.signalCode === null) { run.child.kill(); await run.exit; }
    run.child.stdin.destroy(); run.child.stdout.destroy(); run.child.stderr.destroy();
    cleanup(f);
  }
});

test('启动器异常终止由Job释放本次子进程树', { timeout: 20000 }, async () => {
  const f = await fixture();
  const run = start(f);
  try {
    const ready = await run.ready;
    run.child.kill();
    await run.exit;
    await requireGone(ready.pid);
    await requireGone(ready.grandchild);
  } finally {
    if (run.child.exitCode === null && run.child.signalCode === null) { run.child.kill(); await run.exit; }
    cleanup(f);
  }
});

async function preparationFixture() {
  const environment = `probe-${randomBytes(12).toString('hex')}`;
  const directory = join(process.env.USERPROFILE, '.skylineslink', 'environments', environment);
  const source = join(directory, '离线来源 空格');
  await mkdir(join(source, 'host'), { recursive: true });
  await writeFile(join(directory, '.owned-probe'), environment);
  const content = Buffer.from('独立离线准备夹具\n');
  await writeFile(join(source, 'host/内容.txt'), content);
  const manifest = Buffer.from(JSON.stringify({ productId: 'skylineslink', version: '0.1.0-probe', sourceCommit: 'synthetic-probe', contractVersion: '2',
    files: [{ path: 'host/内容.txt', size: content.length, sha256: hash(content) }] }));
  await writeFile(join(source, 'core-manifest.json'), manifest);
  const activation = JSON.stringify({ productId: 'skylineslink', version: 'prior-probe', coreManifestSha256: '1'.repeat(64) });
  await writeFile(join(directory, 'activation.json'), activation);
  const destination = join(directory, 'releases', '0.1.0-probe');
  return { environment, directory, source, content, manifest, activation, stage: destination, destination };
}

const prepare = f => execFileSync(setup, ['prepare-core', f.source, f.environment.toUpperCase()], { windowsHide: true, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] });
const activate = f => execFileSync(setup, ['activate-core', f.source, f.environment.toUpperCase()], { windowsHide: true, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] });
const activeCore = f => JSON.parse(execFileSync(setup, ['active-core', f.environment.toUpperCase()], { windowsHide: true, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] }));
const activationRecord = f => ({ productId: 'skylineslink', version: JSON.parse(f.manifest.toString()).version, coreManifestSha256: hash(f.manifest) });
const installLauncher = f => execFileSync(setup, ['install-launcher', f.source, f.environment.toUpperCase()], { windowsHide: true, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] });
const launcherStatus = f => execFileSync(setup, ['launcher-status', f.source, f.environment.toUpperCase()], { windowsHide: true, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] }).trim();
const initializeCore = f => execFileSync(setup, ['initialize-core', f.source, f.environment.toUpperCase()], { windowsHide: true, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] });
const removePreparedCore = f => execFileSync(setup, ['remove-prepared-core', f.source, f.environment.toUpperCase()], {
  windowsHide: true, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'],
}).trim();

async function activationFixture({ nativeLauncher } = {}) {
  const f = await preparationFixture();
  const hostPath = 'host/host.cjs';
  const paths = [
    'LICENSE', 'SOURCE.txt', 'runtime/node.exe', 'runtime/Node.LICENSE.txt',
    hostPath, hostPath + '.LEGAL.txt', 'host/host.THIRD_PARTY_NOTICES.txt', 'mod/managed-components.json',
    ...['Contracts', 'Application', 'Infrastructure', 'Mod'].map(name => `mod/SkylinesLink.${name}.dll`),
    'desktop/launcher/SkylinesLink.Launcher.exe', 'desktop/setup/SkylinesLink.Setup.exe',
    'desktop/DOTNET.LICENSE.txt', 'desktop/DOTNET.THIRD-PARTY-NOTICES.txt',
  ];
  const files = [];
  const runtime = nativeLauncher ? runtimeNode : undefined;
  // NativeAOT execution uses real Launcher/Node/fixture-host only. Other bytes
  // remain synthetic file-set inputs and are never loaded as Mod or Setup code.
  for (const path of paths) {
    let source;
    if (nativeLauncher) {
      if (path === 'runtime/node.exe') source = runtimeNodePath;
      else if (path === 'runtime/Node.LICENSE.txt') source = runtime.license.sourcePath;
      else if (path === hostPath) source = join(import.meta.dirname, 'fixture-host.cjs');
      else if (path === 'desktop/launcher/SkylinesLink.Launcher.exe') source = nativeLauncher;
      else if (path.startsWith('desktop/DOTNET.') || path.startsWith('desktop/launcher/'))
        source = join(dirname(nativeLauncher), path.split('/').at(-1));
    }
    const bytes = source ? await readFile(source) : Buffer.from(`Synthetic activation payload: ${path}\n`);
    await mkdir(dirname(join(f.source, path)), { recursive: true });
    await writeFile(join(f.source, path), bytes);
    files.push({ path, size: bytes.length, sha256: hash(bytes) });
  }
  if (nativeLauncher) await verifyNodeRuntime(join(f.source, 'runtime/node.exe'));
  const manifest = Buffer.from(JSON.stringify({ ...JSON.parse(f.manifest.toString()), files }));
  await writeFile(join(f.source, 'core-manifest.json'), manifest);
  return { ...f, manifest, hostPath };
}

async function launcherCandidate(f, version, payload) {
  const path = 'desktop/launcher/SkylinesLink.Launcher.exe';
  const previous = JSON.parse(f.manifest.toString());
  const manifest = Buffer.from(JSON.stringify({ ...previous, version, files: previous.files.map(file =>
    file.path === path ? { path, size: payload.length, sha256: hash(payload) } : file) }));
  await writeFile(join(f.source, path), payload);
  await writeFile(join(f.source, 'core-manifest.json'), manifest);
  const destination = join(f.directory, 'releases', version);
  return { ...f, manifest, destination, stage: destination };
}

test('固定 CLI 仅初始化授权的范围，状态不回显凭据，重复请求不能升级或覆盖', { timeout: 45000 }, async t => {
  const f = await activationFixture();
  const profile = 'Reader.Test';
  const invoke = (exitCode, name, ...args) => {
    const result = spawnSync(launcher, ['--cli', '--profile', name, '--environment', f.environment, ...args],
      { encoding: 'utf8', windowsHide: true, timeout: 8000 });
    assert.ifError(result.error);
    assert.equal(result.status, exitCode, result.stdout);
    assert.equal(result.stderr, '');
    assert.ok(!result.stdout.includes(profile) && !result.stdout.includes(f.environment));
    return JSON.parse(result.stdout);
  };
  try {
    const candidate = await launcherCandidate(f, '0.0.1', await readFile(launcher));
    prepare(candidate);
    activate(candidate);
    const none = { read: false, write: false, control: false, httpConfigured: false };
    assert.deepEqual(invoke(0, profile, 'connection-status').result, { status: 'unconfigured', ...none });
    const modPath = join(candidate.destination, 'mod', 'SkylinesLink.Mod.dll');
    const modBytes = await readFile(modPath);
    const changed = Buffer.from(modBytes);
    changed[0] ^= 1;
    await writeFile(modPath, changed);
    assert.equal(invoke(1, profile, 'authorize-local-read').error.code, 'INVALID_CORE');
    await writeFile(modPath, modBytes);
    assert.equal(invoke(2, profile, 'authorize-local-read', 'extra').error.code, 'INVALID_ARGUMENTS');
    assert.equal(invoke(2, profile, 'set-local-access', 'unknown').error.code, 'INVALID_ARGUMENTS');
    assert.equal(invoke(2, profile, 'reconnect', 'control').error.code, 'INVALID_ARGUMENTS');
    const path = join(f.directory, 'connection', 'authorization.json');
    await assert.rejects(readFile(path), { code: 'ENOENT' });
    const first = spawnSync(launcher, ['--cli', '--profile', profile, '--environment', f.environment, 'authorize-local-read'],
      { encoding: 'utf8', windowsHide: true, timeout: 8000 });
    assert.ifError(first.error);
    const reply = JSON.parse(first.stdout);
    if (first.status === 1 && ['CONNECTION_UNAVAILABLE', 'GAME_AMBIGUOUS'].includes(reply.error.code))
      return t.skip('The game is already running. Leave its connection untouched.');
    assert.equal(first.status, 0, first.stdout);
    assert.deepEqual(reply, { ok: true, result: { status: 'applied', scope: 'read' } });
    const bytes = await readFile(path);
    assert.deepEqual(invoke(0, profile, 'connection-status'), { ok: true, result: { status: 'configured', ...none, read: true } });
    const lost = spawnSync(processProbe, ['lost-access-reply', f.environment, profile],
      { encoding: 'utf8', windowsHide: true, timeout: 8000 });
    assert.ifError(lost.error);
    assert.equal(lost.status, 1);
    const unconfirmed = JSON.parse(lost.stdout);
    assert.equal(unconfirmed.ok, false);
    assert.equal(unconfirmed.error.code, 'ACCESS_UNCONFIRMED');
    assert.deepEqual(unconfirmed.error.observed, { status: 'configured', ...none, read: true });
    assert.ok(!lost.stdout.includes(profile) && !lost.stdout.includes(JSON.parse(bytes).profiles[0].internalToken));
    assert.deepEqual(invoke(0, 'other', 'connection-status').result, { status: 'profile_missing', ...none });
    for (const cmd of ['authorize-local-read', 'authorize-local-control'])
      assert.equal(invoke(1, profile, cmd).error.code, 'CONNECTION_EXISTS');
    for (const args of [['hold-launch'], ['hold-file', join(dirname(path), 'authority.lock')]]) {
      const holder = await boundaryProbe(...args);
      try { assert.equal(invoke(1, profile, 'set-local-access', 'control').error.code, 'CONNECTION_BUSY'); }
      finally { await holder.stop(); }
    }
    const update = join(f.directory, 'local-update.txt');
    await writeFile(update, 'pending', { flag: 'wx' });
    assert.equal(invoke(1, profile, 'set-local-access', 'control').error.code, 'UPDATE_INCOMPLETE');
    assert.equal(await readFile(update, 'utf8'), 'pending');
    await unlink(update);
    const historyPath = join(dirname(path), 'operations.history');
    await writeFile(historyPath, 'other-store', { flag: 'wx' });
    assert.equal(invoke(1, profile, 'set-local-access', 'control').error.code, 'JOURNAL_CHECK_REQUIRED');
    assert.equal(await readFile(historyPath, 'utf8'), 'other-store');
    await unlink(historyPath);
    assert.ok(bytes.equals(await readFile(path)));
    const baseline = JSON.stringify({ ...JSON.parse(bytes), authorityEpoch: 0, profiles: [] });
    await writeFile(path, baseline);
    assert.deepEqual(invoke(0, profile, 'connection-status').result, { status: 'setup_pending', ...none });
    const journalPath = join(dirname(path), 'operations.journal');
    await writeFile(journalPath, 'unverified', { flag: 'wx' });
    assert.equal(invoke(1, profile, 'authorize-local-read').error.code, 'JOURNAL_CHECK_REQUIRED');
    assert.equal(await readFile(path, 'utf8'), baseline);
    assert.equal(await readFile(journalPath, 'utf8'), 'unverified');
    await unlink(journalPath);
    assert.equal(invoke(0, profile, 'authorize-local-read').result.scope, 'read');
    const saved = JSON.parse(await readFile(path));
    assert.equal(saved.recordRevision, 2);
    assert.equal(invoke(1, profile, 'reconnect').error.code, 'GAME_NOT_RUNNING');
    assert.equal(invoke(1, 'other', 'set-local-access', 'control').error.code, 'FIRST_USE_PENDING');
    assert.equal(invoke(0, profile, 'set-local-access', 'control').result.scope, 'control');
    const pending = await readFile(path);
    assert.equal(invoke(0, profile, 'set-local-access', 'control').result.scope, 'control');
    assert.ok(pending.equals(await readFile(path)));
    const config = { privateDirectory: dirname(path), environmentId: f.environment, profileId: profile,
      internalToken: saved.profiles[0].internalToken, coreManifestSha256: hash(candidate.manifest) };
    const activateAndClose = () => {
      const run = spawnSync(runtimeProbe, ['--serve'], { encoding: 'utf8', windowsHide: true, timeout: 10000,
        input: JSON.stringify(config) + '\nstop\n' });
      assert.ifError(run.error);
      assert.equal(run.status, 0, run.stderr);
      assert.deepEqual(run.stdout.trim().split(/\r?\n/u).map(line => JSON.parse(line).kind), ['ready', 'stopped']);
    };
    activateAndClose();
    const active = JSON.parse(await readFile(path));
    assert.equal(active.profiles[0].profileInstanceId, saved.profiles[0].profileInstanceId);
    assert.equal(active.profiles[0].scopeMask, 7);
    assert.equal(active.profiles[0].grantEpoch, JSON.parse(pending).profiles[0].grantEpoch);
    const journal = await readFile(join(dirname(path), 'operations.journal'));
    assert.equal(invoke(0, profile, 'set-local-access', 'revoke').result.scope, 'revoked');
    assert.deepEqual(invoke(0, profile, 'connection-status').result, { status: 'revoked', ...none });
    assert.equal(invoke(1, profile, 'authorize-local-control').error.code, 'CONNECTION_EXISTS');
    assert.equal(invoke(0, profile, 'set-local-access', 'read').result.scope, 'read');
    const restored = JSON.parse(await readFile(path));
    assert.equal(restored.authorityEpoch, active.authorityEpoch);
    assert.ok(restored.profiles[0].grantEpoch > active.profiles[0].grantEpoch);
    assert.ok(restored.profiles[0].internalToken !== saved.profiles[0].internalToken);
    assert.ok(journal.equals(await readFile(join(dirname(path), 'operations.journal'))));
    activateAndClose();
    assert.deepEqual(invoke(0, profile, 'connection-status').result, { status: 'configured', ...none, read: true });
    const full = JSON.parse(await readFile(path));
    while (full.profiles.length < 64) full.profiles.push({
      ...full.profiles[0], profileId: 'account' + full.profiles.length,
      profileInstanceId: randomBytes(16).toString('hex'), internalToken: randomBytes(32).toString('hex'),
    });
    await writeFile(path, JSON.stringify(full));
    assert.equal(invoke(1, 'extra', 'set-local-access', 'read').error.code, 'PROFILE_LIMIT');
    assert.ok((await readFile(path, 'utf8')) === JSON.stringify(full));
    assert.equal(invoke(0, profile, 'set-local-access', 'control').result.scope, 'control');
    for (const damaged of ['', '{']) {
      await writeFile(path, damaged);
      assert.equal(invoke(1, profile, 'connection-status').error.code, 'CONNECTION_UNAVAILABLE');
      assert.equal(invoke(1, profile, 'set-local-access', 'control').error.code, 'CONNECTION_UNAVAILABLE');
      assert.equal(await readFile(path, 'utf8'), damaged);
    }
  } finally { cleanup(f); }
});

test('旧 Core 回收：保护活动与固定入口、整包占用和目录归属，精确续清', { timeout: 30000 }, async () => {
  const old = await activationFixture();
  const nextSource = join(old.directory, 'next-core');
  const candidateLauncher = Buffer.from('next launcher bytes');
  const currentLauncher = join(old.directory, 'launcher', 'SkylinesLink.Launcher.exe');
  const candidateManifest = join(old.destination, 'core-manifest.json');
  const config = join(old.directory, 'connection', 'settings.fixture');
  const record = join(old.directory, 'local-update.txt');
  const unknown = join(old.destination, 'keep.txt');
  const candidatePayload = join(old.destination, 'mod', 'SkylinesLink.Mod.dll');
  const moved = join(old.directory, 'held-release');
  const foreign = join(old.directory, 'unrelated-release');
  let holder;
  let junction = false;
  try {
    await unlink(join(old.directory, 'activation.json'));
    assert.match(initializeCore(old), /^initialized/);
    assert.equal(removePreparedCore(old), 'retained-active');

    await cp(old.source, nextSource, { recursive: true });
    const next = await launcherCandidate({ ...old, source: nextSource }, '0.2.0-probe', candidateLauncher);
    assert.match(prepare(next), /^prepared/);
    assert.match(activate(next), /^activated/);
    assert.equal(removePreparedCore(old), 'retained-launcher');

    assert.match(installLauncher(next), /^installed/);
    await mkdir(dirname(config));
    await writeFile(config, 'retain existing connection');
    await writeFile(record, 'interrupted local update');
    assert.throws(() => removePreparedCore(old), error => error.status === 1 && error.stderr.includes('本地更新尚未结束'));
    await unlink(record);

    const original = await readFile(candidatePayload);
    await writeFile(unknown, 'retain unknown content');
    assert.throws(() => removePreparedCore(old), error => error.status === 1 && error.stderr.includes('verify-core-removal'));
    assert.equal(await readFile(unknown, 'utf8'), 'retain unknown content');
    await unlink(unknown);

    await writeFile(candidatePayload, 'different contents');
    assert.throws(() => removePreparedCore(old), error => error.status === 1 && error.stderr.includes('verify-core-removal'));
    assert.deepEqual(await readFile(candidateManifest), old.manifest);
    assert.deepEqual(await readFile(join(old.destination, 'LICENSE')), await readFile(join(old.source, 'LICENSE')));
    await writeFile(candidatePayload, original);

    holder = await boundaryProbe('hold-read', candidatePayload);
    assert.throws(() => removePreparedCore(old), error => error.status === 1 && error.stderr.includes('verify-core-removal'));
    assert.deepEqual(await readFile(candidatePayload), original);
    assert.deepEqual(await readFile(candidateManifest), old.manifest);
    await holder.stop(); holder = undefined;

    await mkdir(foreign);
    await writeFile(join(foreign, 'keep.txt'), 'retain unrelated content');
    await rename(old.destination, moved);
    await symlink(foreign, old.destination, 'junction');
    junction = true;
    assert.throws(() => removePreparedCore(old), error => error.status === 1 && error.stderr.includes('重解析点'));
    assert.equal(await readFile(join(foreign, 'keep.txt'), 'utf8'), 'retain unrelated content');
    await rmdir(old.destination);
    junction = false;
    await rename(moved, old.destination);

    await unlink(candidatePayload); // A verified prior removal may leave only some assets.
    assert.equal(removePreparedCore(old), 'removed');
    assert.equal(removePreparedCore(old), 'not-installed');
    assert.deepEqual(activeCore(next), activationRecord(next));
    assert.deepEqual(await readFile(currentLauncher), candidateLauncher);
    assert.equal(await readFile(config, 'utf8'), 'retain existing connection');
    assert.deepEqual(await readFile(join(old.source, 'core-manifest.json')), old.manifest);
    assert.equal(await readFile(join(foreign, 'keep.txt'), 'utf8'), 'retain unrelated content');
  } finally {
    await holder?.stop();
    if (junction) await rmdir(old.destination);
    cleanup(old);
  }
});

test('本地首装：完整 Core 留在产品目录，同一组游戏组件无覆盖发布和重试', { timeout: 25000 }, async () => {
  const f = await activationFixture();
  const game = join(f.directory, '游戏 程序');
  const gameData = join(game, 'Cities2_Data');
  const userData = join(f.directory, '用户 数据');
  const mods = join(userData, 'Mods');
  const destination = join(mods, 'SkylinesLink');
  const stage = join(userData, '.skylineslink-install');
  const activation = join(f.directory, 'activation.json');
  const install = () => JSON.parse(execFileSync(processProbe, ['install-game-fixture', f.source, game, userData, f.environment],
    { windowsHide: true, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] }));
  try {
    await unlink(activation);
    await mkdir(join(gameData, 'Managed'), { recursive: true });
    await writeFile(join(game, 'Cities2.exe'), '');
    await writeFile(join(gameData, 'Managed', 'Game.dll'), '');
    await writeFile(join(gameData, 'app.info'), 'Colossal Order\nCities Skylines II');
    await mkdir(join(userData, 'Logs'), { recursive: true });
    await writeFile(join(userData, 'Logs', 'FileSystem.log'),
      `[2026-01-01 00:00:00,000] [INFO]  Storage info:\n  User data path: ${userData}\n  Game data path: ${gameData}\n`);
    const manifest = JSON.parse(f.manifest.toString());

    await mkdir(destination, { recursive: true });
    const existing = join(destination, 'other.txt');
    await writeFile(existing, 'keep');
    assert.throws(install, error => error.status === 1 && /inspect-local-target/.test(error.stderr));
    assert.equal(await readFile(existing, 'utf8'), 'keep');
    await assert.rejects(readFile(activation), { code: 'ENOENT' });
    await unlink(existing);
    await rmdir(destination);

    const other = join(mods, '另一份 模组');
    await mkdir(other);
    await writeFile(join(other, 'SkylinesLink.Mod.dll'), 'another copy');
    assert.throws(install, error => error.status === 1 && /inspect-local-conflicts/.test(error.stderr));
    assert.equal(await readFile(join(other, 'SkylinesLink.Mod.dll'), 'utf8'), 'another copy');
    await rename(other, join(mods, '.inert'));

    await mkdir(dirname(f.destination), { recursive: true });
    await writeFile(f.destination, 'blocked Core directory');
    assert.throws(install, error => error.status === 1 && /inspect-release/.test(error.stderr));
    await assert.rejects(readdir(stage), { code: 'ENOENT' });
    await assert.rejects(readFile(activation), { code: 'ENOENT' });
    await unlink(f.destination);

    await mkdir(stage);
    const unfinishedMarker = join(stage, '.core-sha256.next');
    await writeFile(unfinishedMarker, 'partial marker');
    const occupied = join(f.directory, 'activation.next');
    await mkdir(occupied);
    assert.throws(install, error => error.status === 1 && /activation/.test(error.stderr));
    await assert.rejects(readFile(unfinishedMarker), { code: 'ENOENT' });
    assert.equal(await readFile(join(stage, '.core-sha256'), 'utf8'), hash(f.manifest));
    await assert.rejects(readdir(destination), { code: 'ENOENT' });

    await writeFile(join(stage, 'SkylinesLink.Mod.dll'), 'partial payload');
    assert.throws(install, error => error.status === 1 && /activation/.test(error.stderr));
    assert.deepEqual(await readFile(join(stage, 'SkylinesLink.Mod.dll')), await readFile(join(f.source, 'mod/SkylinesLink.Mod.dll')));
    await rmdir(occupied);

    assert.deepEqual(install(), { Status: 'installed', CoreStatus: 'initialized', ModDirectory: destination });
    const gameFiles = manifest.files.filter(entry => entry.path.startsWith('mod/') && entry.path.endsWith('.dll'));
    assert.deepEqual((await readdir(destination)).sort(), ['.core-sha256', ...gameFiles.map(file => file.path.split('/')[1])].sort());
    for (const file of gameFiles) {
      assert.equal(hash(await readFile(join(destination, file.path.split('/')[1]))), file.sha256);
    }
    assert.deepEqual(await readFile(join(f.destination, 'SOURCE.txt')), await readFile(join(f.source, 'SOURCE.txt')));
    await assert.rejects(readdir(join(f.destination, 'source')), { code: 'ENOENT' });
    assert.deepEqual(activeCore(f), activationRecord(f));
    await assert.rejects(readdir(stage), { code: 'ENOENT' });
    await assert.rejects(readdir(join(f.directory, 'connection')), { code: 'ENOENT' });
    assert.deepEqual(install(), { Status: 'already-installed', CoreStatus: 'already-initialized', ModDirectory: destination });

    const inactive = join(mods, '.inert');
    await rename(inactive, other);
    assert.throws(install, error => error.status === 1 && /inspect-local-conflicts/.test(error.stderr));
    assert.equal(await readFile(join(other, 'SkylinesLink.Mod.dll'), 'utf8'), 'another copy');
    assert.deepEqual(activeCore(f), activationRecord(f));
    await rename(other, inactive);
    assert.equal(install().Status, 'already-installed');

    const previous = join(userData, '.skylineslink-previous');
    await rename(destination, previous);
    assert.throws(install, error => error.status === 1 && /inspect-local-stage/.test(error.stderr));
    await assert.rejects(readdir(destination), { code: 'ENOENT' });
    assert.equal(await readFile(join(previous, '.core-sha256'), 'utf8'), hash(f.manifest));
    await rename(previous, join(f.directory, 'previous-target'));

    // The target has no local installation or removal receipt. An identical
    // Core can already be active through bundled (marketplace) preparation.
    const connection = join(f.directory, 'connection', 'configuration.fixture');
    const launcher = join(f.directory, 'launcher', 'SkylinesLink.Launcher.exe');
    const activeBytes = await readFile(activation);
    const launcherBytes = await readFile(launcher);
    await mkdir(dirname(connection));
    await writeFile(connection, 'keep current connection');
    assert.deepEqual(install(), { Status: 'installed', CoreStatus: 'already-initialized', ModDirectory: destination });
    assert.deepEqual(await readFile(activation), activeBytes);
    assert.deepEqual(await readFile(launcher), launcherBytes);
    assert.equal(await readFile(connection, 'utf8'), 'keep current connection');
    assert.equal(await readFile(join(destination, '.core-sha256'), 'utf8'), hash(f.manifest));
    assert.equal(install().Status, 'already-installed');
    await rename(destination, join(f.directory, 'another-detached-target'));
    await launcherCandidate(f, JSON.parse(f.manifest.toString()).version, Buffer.from('different bytes for the same release'));
    assert.throws(install, error => error.status === 1 && /inspect-local-update.*同版/.test(error.stderr));
    await assert.rejects(readdir(destination), { code: 'ENOENT' });
    assert.deepEqual(await readFile(activation), activeBytes);
    assert.deepEqual(await readFile(launcher), launcherBytes);
    assert.equal(await readFile(connection, 'utf8'), 'keep current connection');

    const nextBytes = Buffer.from('next stable launcher');
    const next = await launcherCandidate(f, '0.0.2', nextBytes);
    const launchGuard = () => spawnSync(processProbe, ['local-mod-launch-guard', game, userData, f.environment],
      { windowsHide: true, encoding: 'utf8' }).status;
    await rename(mods, join(f.directory, 'old-empty-mods'));
    await mkdir(occupied);
    assert.throws(install, error => error.status === 1 && /write-activation/.test(error.stderr));
    const intent = join(f.directory, 'local-update.txt');
    assert.equal((await readFile(intent, 'utf8')).split('\n').at(-1), 'core-only');
    assert.deepEqual(await readFile(activation), activeBytes);
    assert.equal(await readFile(join(destination, '.core-sha256'), 'utf8'), hash(next.manifest));
    await assert.rejects(readdir(join(userData, '.skylineslink-previous')), { code: 'ENOENT' });
    assert.equal(launchGuard(), 27);
    await rmdir(occupied);

    assert.deepEqual(install(), { Status: 'updated', CoreStatus: 'activated', ModDirectory: destination });
    assert.deepEqual(activeCore(f), activationRecord(next));
    assert.deepEqual(await readFile(launcher), nextBytes);
    assert.equal(await readFile(connection, 'utf8'), 'keep current connection');
    assert.deepEqual(await readFile(join(f.destination, 'core-manifest.json')), f.manifest);
    await assert.rejects(readFile(intent), { code: 'ENOENT' });
    await assert.rejects(readdir(stage), { code: 'ENOENT' });
    assert.equal(launchGuard(), 0);
    assert.equal(install().Status, 'already-installed');
  } finally { cleanup(f); }
});

const legacyBurst = 'SkylinesLink.Mod_win_x86_64.dll';
async function declareLegacyBurst(f, destination) {
  const active = activeCore(f);
  const release = join(f.directory, 'releases', active.version);
  const path = join(release, 'core-manifest.json');
  const manifest = JSON.parse(await readFile(path, 'utf8'));
  const bytes = Buffer.from('previous Windows Burst library');
  manifest.files.push({ path: 'mod/' + legacyBurst, size: bytes.length, sha256: hash(bytes) });
  const content = JSON.stringify(manifest);
  await writeFile(join(release, 'mod', legacyBurst), bytes);
  await writeFile(path, content);
  await writeFile(join(f.directory, 'activation.json'), JSON.stringify({ ...active, coreManifestSha256: hash(content) }));
  await writeFile(join(destination, '.core-sha256'), hash(content));
  return bytes;
}

test('本地更新：占用只暂存，按同一包续接并清理已替换组件', { timeout: 40000 }, async () => {
  const old = await activationFixture();
  const source = await activationFixture();
  const game = join(old.directory, '游戏 程序');
  const gameData = join(game, 'Cities2_Data');
  const data = join(old.directory, '用户 数据');
  const destination = join(data, 'Mods', 'SkylinesLink');
  const staged = join(data, '.skylineslink-install');
  const backup = join(data, '.skylineslink-previous');
  const record = join(old.directory, 'local-update.txt');
  const activation = join(old.directory, 'activation.json');
  const entry = join(old.directory, 'launcher', 'SkylinesLink.Launcher.exe');
  const dll = 'SkylinesLink.Mod.dll';
  const invoke = (file, args) => execFileSync(file, args, { windowsHide: true, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] });
  const install = packagePath => JSON.parse(invoke(processProbe, ['install-game-fixture', packagePath, game, data, old.environment]));
  const refusesAt = step => error => error.status === 1 && error.stderr.includes(step);
  let holder;
  try {
    await unlink(activation);
    await mkdir(join(gameData, 'Managed'), { recursive: true });
    await writeFile(join(game, 'Cities2.exe'), '');
    await writeFile(join(gameData, 'Managed', 'Game.dll'), '');
    await writeFile(join(gameData, 'app.info'), 'Colossal Order\nCities Skylines II');
    await mkdir(join(data, 'Logs'), { recursive: true });
    await writeFile(join(data, 'Logs', 'FileSystem.log'),
      '[INFO]  Storage info:\n  User data path: ' + data + '\n  Game data path: ' + gameData + '\n');
    assert.equal(install(old.source).Status, 'installed');
    const oldMod = await readFile(join(destination, dll)), oldEntry = await readFile(entry);
    const config = join(old.directory, 'connection', 'preserve-settings.fixture');
    await mkdir(dirname(config));
    await writeFile(config, 'keep original settings');

    const newEntry = Buffer.from('different stable launcher');
    const next = await launcherCandidate(source, '0.0.2', newEntry);
    const manifest = JSON.parse(next.manifest.toString());
    const image = manifest.files.find(file => file.path === 'mod/' + dll);
    const newMod = Buffer.from('different complete mod');
    image.sha256 = hash(newMod);
    image.size = newMod.length;
    await writeFile(join(next.source, image.path), newMod);
    const nextManifest = Buffer.from(JSON.stringify(manifest));
    await writeFile(join(next.source, 'core-manifest.json'), nextManifest);

    const nextRelease = join(old.directory, 'releases', manifest.version);
    await writeFile(nextRelease, 'blocked Core directory');
    assert.throws(() => install(next.source), refusesAt('inspect-release'));
    assert.deepEqual(activeCore(old), activationRecord(old));
    assert.deepEqual(await readFile(entry), oldEntry);
    assert.deepEqual(await readFile(join(destination, dll)), oldMod);
    await assert.rejects(readdir(staged), { code: 'ENOENT' });
    await assert.rejects(readFile(record), { code: 'ENOENT' });
    await unlink(nextRelease);

    holder = await boundaryProbe('hold-read', activation);
    assert.throws(() => install(next.source), refusesAt('check-local-update-use'));
    assert.deepEqual(await readFile(entry), oldEntry);
    assert.deepEqual(await readFile(join(destination, dll)), oldMod);
    assert.deepEqual(await readFile(join(staged, dll)), newMod);
    await assert.rejects(readFile(record), { code: 'ENOENT' });
    await holder.stop(); holder = undefined;

    holder = await boundaryProbe('hold-read', entry);
    assert.throws(() => install(next.source), refusesAt('publish-launcher'));
    assert.deepEqual(activeCore(old), activationRecord(old));
    assert.deepEqual(await readFile(join(destination, dll)), oldMod);
    assert.throws(() => install(old.source), refusesAt('inspect-local-update'));
    assert.throws(() => invoke(setup, ['activate-core', next.source, old.environment]), error => error.status === 1);
    await holder.stop(); holder = undefined;

    holder = await boundaryProbe('hold-read', join(destination, dll));
    assert.throws(() => install(next.source), refusesAt('publish-local-update'));
    assert.deepEqual(activeCore(old), activationRecord(old));
    assert.deepEqual(await readFile(join(destination, dll)), oldMod);
    await holder.stop(); holder = undefined;

    // The old directory has moved when a previous installation is interrupted.
    await rename(destination, backup);
    holder = await boundaryProbe('hold-read', join(backup, dll));
    assert.throws(() => install(next.source), refusesAt('finish-local-update'));
    assert.deepEqual(await readFile(join(destination, dll)), newMod);
    assert.deepEqual(activeCore(old), { productId: 'skylineslink', version: manifest.version, coreManifestSha256: hash(nextManifest) });
    assert.deepEqual(await readFile(join(backup, dll)), oldMod);
    await holder.stop(); holder = undefined;

    assert.deepEqual(install(next.source), { Status: 'updated', CoreStatus: 'activated', ModDirectory: destination });
    await assert.rejects(readFile(record), { code: 'ENOENT' });
    await assert.rejects(readdir(staged), { code: 'ENOENT' });
    await assert.rejects(readdir(backup), { code: 'ENOENT' });
    assert.deepEqual(await readFile(entry), newEntry);
    assert.equal(await readFile(join(destination, '.core-sha256'), 'utf8'), hash(nextManifest));
    assert.equal(await readFile(config, 'utf8'), 'keep original settings');
    assert.equal(install(next.source).Status, 'already-installed');

    const final = await launcherCandidate({ ...next, manifest: nextManifest }, '0.0.3', Buffer.from('third stable launcher'));
    const native = join(destination, legacyBurst);
    await writeFile(native, 'unowned file');
    assert.throws(() => install(final.source), refusesAt('inspect-local-update'));
    const bytes = await declareLegacyBurst(old, destination);
    assert.throws(() => install(nextRelease), refusesAt('verify-source'));
    assert.throws(() => install(final.source), refusesAt('inspect-local-update'));
    assert.equal(await readFile(native, 'utf8'), 'unowned file');
    await writeFile(native, bytes);
    assert.equal(install(final.source).Status, 'updated');
    await assert.rejects(readFile(native), { code: 'ENOENT' });
    assert.equal(activeCore(old).version, '0.0.3');
    assert.equal(await readFile(join(destination, '.core-sha256'), 'utf8'), hash(final.manifest));
    await assert.rejects(readdir(backup), { code: 'ENOENT' });
    await assert.rejects(readFile(record), { code: 'ENOENT' });
    assert.deepEqual(await readFile(join(old.destination, 'core-manifest.json')), old.manifest);
  } finally {
    await holder?.stop();
    cleanup(old);
    cleanup(source);
  }
});

test('本地卸载：按活动清单移除、保护占用与其他内容、续清和同源重装', { timeout: 30000 }, async () => {
  const f = await activationFixture();
  const game = join(f.directory, '游戏 程序');
  const gameData = join(game, 'Cities2_Data');
  const data = join(f.directory, '用户 数据');
  const destination = join(data, 'Mods', 'SkylinesLink');
  const detached = join(data, '.skylineslink-removed');
  const dll = 'SkylinesLink.Mod.dll';
  const activation = join(f.directory, 'activation.json');
  const entry = join(f.directory, 'launcher', 'SkylinesLink.Launcher.exe');
  const run = args => execFileSync(processProbe, args, { windowsHide: true, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] });
  const install = () => JSON.parse(run(['install-game-fixture', f.source, game, data, f.environment]));
  const uninstall = () => JSON.parse(run(['uninstall-local-mod-fixture', game, data, f.environment]));
  const launchGuard = () => run(['local-mod-launch-guard', game, data]);
  const refusesAt = step => error => error.status === 1 && error.stderr.includes(step);
  let holder;
  try {
    await unlink(activation);
    await mkdir(join(gameData, 'Managed'), { recursive: true });
    await writeFile(join(game, 'Cities2.exe'), '');
    await writeFile(join(gameData, 'Managed', 'Game.dll'), '');
    await writeFile(join(gameData, 'app.info'), 'Colossal Order\nCities Skylines II');
    await mkdir(join(data, 'Logs'), { recursive: true });
    await writeFile(join(data, 'Logs', 'FileSystem.log'),
      '[INFO]  Storage info:\n  User data path: ' + data + '\n  Game data path: ' + gameData + '\n');
    assert.equal(uninstall().Status, 'not-installed');
    assert.equal(install().Status, 'installed');
    launchGuard();

    const config = join(f.directory, 'connection', 'configuration.fixture');
    await mkdir(dirname(config));
    await writeFile(config, 'retain settings and history');
    const foreign = join(data, 'Mods', 'other-mod', 'Other.Mod.dll');
    await mkdir(dirname(foreign));
    await writeFile(foreign, 'retain unrelated mod');
    const original = await readFile(join(destination, dll));
    const stable = await readFile(entry);
    const unknown = join(destination, 'unrecognized.txt');
    await writeFile(unknown, 'retain unknown local file');
    assert.throws(uninstall, refusesAt('detach-local-mod'));
    assert.equal(await readFile(unknown, 'utf8'), 'retain unknown local file');
    await unlink(unknown);

    holder = await boundaryProbe('hold-read', join(destination, dll));
    assert.throws(uninstall, refusesAt('detach-local-mod'));
    assert.deepEqual(await readFile(join(destination, dll)), original);
    await assert.rejects(readdir(detached), { code: 'ENOENT' });
    await holder.stop(); holder = undefined;
    assert.deepEqual(uninstall(), { Status: 'uninstalled', ModDirectory: destination });
    await assert.rejects(readdir(destination), { code: 'ENOENT' });
    assert.deepEqual(await readdir(detached), ['.core-sha256']);
    assert.throws(launchGuard, error => error.status === 27);
    assert.equal(uninstall().Status, 'already-uninstalled');
    assert.equal(install().Status, 'installed');
    await assert.rejects(readdir(detached), { code: 'ENOENT' });
    launchGuard();

    // Simulate interruption after the first publication, before cleanup.
    await rename(destination, detached);
    holder = await boundaryProbe('hold-read', join(detached, dll));
    assert.throws(uninstall, refusesAt('clean-local-mod'));
    assert.throws(install, refusesAt('inspect-local-removal'));
    assert.deepEqual(await readFile(join(detached, dll)), original);
    await holder.stop(); holder = undefined;
    assert.equal(uninstall().Status, 'uninstalled');
    assert.deepEqual(await readFile(entry), stable);
    assert.deepEqual(activeCore(f), activationRecord(f));
    assert.equal(await readFile(config, 'utf8'), 'retain settings and history');
    assert.equal(await readFile(foreign, 'utf8'), 'retain unrelated mod');
    assert.deepEqual(await readFile(join(f.destination, 'core-manifest.json')), f.manifest);
    assert.equal(install().Status, 'installed');
    assert.deepEqual(await readFile(join(destination, dll)), original);
    launchGuard();

    assert.equal(uninstall().Status, 'uninstalled');
    const next = await launcherCandidate(f, '0.0.2', Buffer.from('reinstall with newer core'));
    assert.equal(install().Status, 'updated');
    assert.equal(activeCore(f).version, '0.0.2');
    assert.equal(await readFile(join(destination, '.core-sha256'), 'utf8'), hash(next.manifest));
    await assert.rejects(readdir(detached), { code: 'ENOENT' });
    assert.equal(await readFile(config, 'utf8'), 'retain settings and history');
    launchGuard();

    await writeFile(join(destination, legacyBurst), await declareLegacyBurst(f, destination));
    assert.equal(uninstall().Status, 'uninstalled');
    assert.deepEqual(await readdir(detached), ['.core-sha256']);
    assert.equal(await readFile(config, 'utf8'), 'retain settings and history');
  } finally {
    await holder?.stop();
    cleanup(f);
  }
});

async function seedPreparation(f) {
  await mkdir(join(f.stage, 'host'), { recursive: true });
  await writeFile(join(f.stage, 'preparation-manifest.json'), f.manifest);
}

test('安装收尾：版本目录无法创建与激活记录对象错误分别回报', async () => {
  const f = await activationFixture();
  try {
    await unlink(join(f.directory, 'activation.json'));
    await writeFile(join(f.directory, 'setup.lock'), '');
    await mkdir(dirname(f.destination));
    await writeFile(f.destination, 'occupied version path');
    for (const command of ['prepare-core', 'initialize-core']) {
      const attempt = spawnSync(setup, [command, f.source, f.environment], { windowsHide: true, encoding: 'utf8' });
      assert.ifError(attempt.error);
      assert.ok(attempt.status > 0, attempt.stderr);
      const result = JSON.parse(attempt.stdout);
      assert.deepEqual([result.status, result.step, result.operation], ['failed', 'inspect-release', 'create-directory']);
      assert.deepEqual([result.launcherPublicationAttempted, result.activationPublicationAttempted, result.modPublicationAttempted],
        [false, false, false]);
    }
    assert.equal(await readFile(f.destination, 'utf8'), 'occupied version path');
    const activation = join(f.directory, 'activation.json');
    await assert.rejects(readFile(activation), { code: 'ENOENT' });
    await mkdir(activation);
    const wrongKind = spawnSync(setup, ['initialize-core', f.source, f.environment], { windowsHide: true, encoding: 'utf8' });
    assert.ifError(wrongKind.error);
    assert.equal(wrongKind.status, 1, wrongKind.stderr);
    const response = JSON.parse(wrongKind.stdout);
    assert.deepEqual([response.status, response.code, response.step], ['failed', 'CORE_SETUP_FAILED', 'inspect-existing-activation']);
    assert.equal(response.operation, undefined);
    assert.equal(response.activationPublicationAttempted, false);
    assert.deepEqual(await readdir(activation), []);
  } finally { cleanup(f); }
});

test('离线准备：白名单、中文空格路径、重复复用，保留原激活和连接归属', async () => {
  const f = await preparationFixture();
  try {
    await writeFile(join(f.source, 'unlisted.private'), 'fixture-only-do-not-copy');
    assert.match(prepare(f), /^prepared\r?\n/);
    assert.deepEqual(await readFile(join(f.destination, 'host/内容.txt')), f.content);
    assert.deepEqual((await readdir(f.destination)).sort(), ['core-manifest.json', 'host']);
    assert.match(prepare(f), /^already-prepared\r?\n/);
    assert.equal(await readFile(join(f.directory, 'activation.json'), 'utf8'), f.activation);
    assert.equal((await readdir(f.directory)).includes('connection'), false);
  } finally { cleanup(f); }
});

test('离线准备：未发布的归属清单可以重写，夹带其他内容时保留现场', async () => {
  const f = await preparationFixture();
  try {
    await mkdir(f.stage, { recursive: true });
    const slot = join(f.stage, 'preparation-manifest.next');
    await writeFile(slot, '{partial');
    const unrelated = join(f.stage, 'keep.txt');
    await writeFile(unrelated, 'preserve');
    assert.throws(() => prepare(f));
    assert.equal(await readFile(slot, 'utf8'), '{partial');
    assert.equal(await readFile(unrelated, 'utf8'), 'preserve');

    await unlink(unrelated);
    assert.match(prepare(f), /^prepared\r?\n/);
    assert.deepEqual(await readFile(join(f.destination, 'core-manifest.json')), f.manifest);
    assert.deepEqual((await readdir(f.destination)).sort(), ['core-manifest.json', 'host']);
  } finally { cleanup(f); }
});

test('离线准备：清单相符的半写文件重建，损坏元数据拒绝猜测', async () => {
  const f = await preparationFixture();
  try {
    await seedPreparation(f);
    await writeFile(join(f.stage, 'host/内容.txt'), 'half-written');
    assert.match(prepare(f), /^prepared\r?\n/);
    assert.deepEqual(await readFile(join(f.destination, 'host/内容.txt')), f.content);
  } finally { cleanup(f); }
  const corrupt = await preparationFixture();
  try {
    await seedPreparation(corrupt);
    await writeFile(join(corrupt.stage, 'preparation-manifest.json'), '{incomplete');
    assert.throws(() => prepare(corrupt));
    assert.equal(await readFile(join(corrupt.stage, 'preparation-manifest.json'), 'utf8'), '{incomplete');
    assert.equal(await readFile(join(corrupt.directory, 'activation.json'), 'utf8'), corrupt.activation);
    assert.equal((await readdir(corrupt.destination)).includes('core-manifest.json'), false);
  } finally { cleanup(corrupt); }
});

test('离线准备：同版不同清单、成品额外文件均拒绝，不覆盖或删旧内容', async () => {
  const f = await preparationFixture();
  try {
    prepare(f);
    const changed = JSON.parse(f.manifest.toString());
    changed.sourceCommit = 'different-source-probe';
    await writeFile(join(f.source, 'core-manifest.json'), JSON.stringify(changed));
    assert.throws(() => prepare(f));
    assert.deepEqual(await readFile(join(f.destination, 'core-manifest.json')), f.manifest);
    await writeFile(join(f.source, 'core-manifest.json'), f.manifest);
    await writeFile(join(f.destination, 'unknown-file'), 'do-not-delete');
    assert.throws(() => prepare(f));
    assert.equal(await readFile(join(f.destination, 'unknown-file'), 'utf8'), 'do-not-delete');
    assert.equal(await readFile(join(f.directory, 'activation.json'), 'utf8'), f.activation);
  } finally { cleanup(f); }
});

test('离线准备：硬链接半写目标拒绝截断，未知暂存文件拒绝清理', async () => {
  const f = await preparationFixture();
  try {
    await seedPreparation(f);
    const sentinel = join(f.directory, 'sentinel.txt');
    await writeFile(sentinel, 'preserve-sentinel');
    await link(sentinel, join(f.stage, 'host/内容.txt'));
    assert.throws(() => prepare(f));
    assert.equal(await readFile(sentinel, 'utf8'), 'preserve-sentinel');
    assert.equal((await readdir(f.destination)).includes('core-manifest.json'), false);
  } finally { cleanup(f); }
  const extra = await preparationFixture();
  try {
    await seedPreparation(extra);
    await writeFile(join(extra.stage, 'unknown-file'), 'do-not-delete');
    assert.throws(() => prepare(extra));
    assert.equal(await readFile(join(extra.stage, 'unknown-file'), 'utf8'), 'do-not-delete');
    assert.equal(await readFile(join(extra.directory, 'activation.json'), 'utf8'), extra.activation);
  } finally { cleanup(extra); }
});

async function boundaryProbe(...args) {
  const probe = join(root, 'artifacts/dotnet/bin/SkylinesLink.ProcessProbe/debug/SkylinesLink.ProcessProbe.exe');
  const child = spawn(probe, args, { windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'] });
  const exit = once(child, 'exit');
  const lines = createInterface({ input: child.stdout });
  const iterator = lines[Symbol.asyncIterator]();
  const read = async () => (await within(iterator.next())).value;
  try {
    assert.equal(await read(), 'held');
    return { child, read, stop: async () => { child.stdin.end(); await within(exit); lines.close(); } };
  } catch (error) { child.kill(); await exit; lines.close(); throw error; }
}

test('离线准备：发布清单时仍固定目录和载荷句柄，禁止并发替换或改写', async () => {
  const f = await preparationFixture();
  let probe;
  try {
    const directory = join(f.directory, 'guard-probe');
    await mkdir(directory);
    await writeFile(join(directory, 'payload.txt'), 'preserve-payload');
    probe = await boundaryProbe('preparation-boundary', directory);
    await assert.rejects(rename(directory, join(f.directory, 'replaced-guard')));
    await assert.rejects(writeFile(join(directory, 'preparation-manifest.json'), 'bad'));
    await assert.rejects(writeFile(join(directory, 'payload.txt'), 'bad'));
    probe.child.stdin.write('publish\n');
    assert.equal(await probe.read(), 'published');
    await assert.rejects(writeFile(join(directory, 'core-manifest.json'), 'bad'));
    await assert.rejects(writeFile(join(directory, 'payload.txt'), 'bad'));
    await probe.stop(); probe = undefined;
    assert.equal(await readFile(join(directory, 'core-manifest.json'), 'utf8'), 'manifest-probe');
    assert.equal(await readFile(join(directory, 'payload.txt'), 'utf8'), 'preserve-payload');
  } finally { if (probe) await probe.stop(); cleanup(f); }
});

test('离线准备：并行Setup明确失败，连接长租约不阻塞版本准备', async () => {
  const f = await preparationFixture();
  let holder;
  try {
    holder = await boundaryProbe('hold-file', join(f.directory, 'setup.lock'));
    assert.throws(() => prepare(f), error => /open-setup-lock/.test(error.stderr) && /安装锁正在被占用/.test(error.stderr));
    assert.equal(await readFile(join(f.directory, 'activation.json'), 'utf8'), f.activation);
    await holder.stop(); holder = undefined;
    await mkdir(join(f.directory, 'connection'));
    holder = await boundaryProbe('hold-file', join(f.directory, 'connection/authority.lock'));
    assert.match(prepare(f), /^prepared\r?\n/);
    assert.equal(await readFile(join(f.directory, 'activation.json'), 'utf8'), f.activation);
  } finally { if (holder) await holder.stop(); cleanup(f); }
});

test('离线准备：已有安装锁只需读权限，且锁文件原字节保持', async () => {
  const f = await preparationFixture();
  const lock = join(f.directory, 'setup.lock');
  const marker = 'existing setup lock';
  try {
    await writeFile(lock, marker);
    await chmod(lock, 0o444);
    assert.match(prepare(f), /^prepared\r?\n/);
    assert.equal(await readFile(lock, 'utf8'), marker);
    assert.equal(await readFile(join(f.directory, 'activation.json'), 'utf8'), f.activation);
  } finally {
    await chmod(lock, 0o666).catch(error => { if (error.code !== 'ENOENT') throw error; });
    cleanup(f);
  }
});

test('显式激活：首次发布、同版幂等和已丢旧载荷的替换均可核实际活动值', { timeout: 20000 }, async () => {
  const f = await activationFixture();
  try {
    await unlink(join(f.directory, 'activation.json'));
    assert.match(prepare(f), /^prepared\r?\n/);
    await assert.rejects(readFile(join(f.directory, 'activation.json')), { code: 'ENOENT' });
    assert.match(activate(f), /^activated\r?\n/);
    const expected = activationRecord(f), published = await readFile(join(f.directory, 'activation.json'));
    assert.deepEqual(JSON.parse(published), expected);
    assert.deepEqual(activeCore(f), expected);
    assert.match(activate(f), /^already-active\r?\n/);
    assert.deepEqual(await readFile(join(f.directory, 'activation.json')), published);
    await assert.rejects(readFile(join(f.directory, 'activation.next')), { code: 'ENOENT' });
    assert.equal((await readdir(f.directory)).includes('connection'), false);

    await writeFile(join(f.directory, 'activation.json'), f.activation);
    await assert.rejects(readdir(join(f.directory, 'releases', 'prior-probe')), { code: 'ENOENT' });
    assert.match(activate(f), /^activated\r?\n/);
    assert.deepEqual(activeCore(f), expected, 'a valid old record does not require an intact old release to select the verified new core');
    await assert.rejects(readFile(join(f.directory, 'activation.next')), { code: 'ENOENT' });
  } finally { cleanup(f); }
});

test('显式激活：未准备、损坏和冲突不发布，也不把遗留槽当恢复任务', { timeout: 20000 }, async () => {
  const f = await activationFixture();
  const slot = 'uncommitted previous attempt';
  try {
    await writeFile(join(f.directory, 'activation.next'), slot);
    assert.throws(() => activate(f), error => error.status === 1 && /verify-prepared/.test(error.stderr));
    assert.equal(await readFile(join(f.directory, 'activation.json'), 'utf8'), f.activation);
    assert.equal(await readFile(join(f.directory, 'activation.next'), 'utf8'), slot);
    prepare(f);
    const payload = join(f.destination, f.hostPath);
    await writeFile(payload, 'corrupted prepared payload');
    assert.throws(() => activate(f), error => error.status === 1 && /verify-prepared/.test(error.stderr));
    assert.equal(await readFile(payload, 'utf8'), 'corrupted prepared payload');
    assert.equal(await readFile(join(f.directory, 'activation.json'), 'utf8'), f.activation);
    await copyFile(join(f.source, f.hostPath), payload);

    const incomplete = JSON.parse(f.manifest.toString());
    incomplete.files = incomplete.files.filter(file => file.path !== 'desktop/DOTNET.THIRD-PARTY-NOTICES.txt');
    await writeFile(join(f.source, 'core-manifest.json'), JSON.stringify(incomplete));
    assert.throws(() => activate(f), error => error.status === 1 && /verify-source/.test(error.stderr));
    assert.equal(await readFile(join(f.directory, 'activation.next'), 'utf8'), slot);
    const extraPath = 'diagnostics.json';
    const extraBytes = Buffer.from('{"purpose":"test"}');
    await writeFile(join(f.source, extraPath), extraBytes);
    const extra = JSON.parse(f.manifest.toString());
    extra.files.push({ path: extraPath, size: extraBytes.length, sha256: hash(extraBytes) });
    await writeFile(join(f.source, 'core-manifest.json'), JSON.stringify(extra));
    assert.throws(() => activate(f), error => error.status === 1 && /verify-source/.test(error.stderr));
    assert.equal(await readFile(join(f.directory, 'activation.json'), 'utf8'), f.activation);
    await unlink(join(f.source, extraPath));
    await writeFile(join(f.source, 'core-manifest.json'), f.manifest);

    for (const changed of [{ ...activationRecord(f), coreManifestSha256: '2'.repeat(64) },
      { ...activationRecord(f), version: activationRecord(f).version.toUpperCase() }]) {
      const conflict = JSON.stringify(changed);
      await writeFile(join(f.directory, 'activation.json'), conflict);
      assert.throws(() => activate(f), error => error.status === 1 && /inspect-activation/.test(error.stderr));
      assert.equal(await readFile(join(f.directory, 'activation.json'), 'utf8'), conflict);
    }
    const corrupt = '{"incomplete":';
    await writeFile(join(f.directory, 'activation.json'), corrupt);
    assert.throws(() => activate(f), error => error.status === 1 && /inspect-activation/.test(error.stderr));
    assert.equal(await readFile(join(f.directory, 'activation.json'), 'utf8'), corrupt);
    assert.equal(await readFile(join(f.directory, 'activation.next'), 'utf8'), slot);
  } finally { cleanup(f); }
});

test('显式激活：按游戏绑定共享模式持只读pin，允许同版核验并阻止版本切换', { timeout: 20000 }, async () => {
  const f = await activationFixture();
  let holder;
  try {
    prepare(f); activate(f);
    const previous = await readFile(join(f.directory, 'activation.json')), expected = activationRecord(f);
    const leftover = 'partial activation scratch';
    await writeFile(join(f.directory, 'activation.next'), leftover);
    holder = await boundaryProbe('hold-read', join(f.directory, 'activation.json'));
    assert.match(activate(f), /^already-active\r?\n/);
    assert.deepEqual(await readFile(join(f.directory, 'activation.json')), previous);
    assert.equal(await readFile(join(f.directory, 'activation.next'), 'utf8'), leftover);

    const manifest = Buffer.from(JSON.stringify({ ...JSON.parse(f.manifest.toString()), version: '0.2.0-probe' }));
    const next = { ...f, manifest, stage: join(f.directory, 'releases', '0.2.0-probe'), destination: join(f.directory, 'releases', '0.2.0-probe') };
    await writeFile(join(next.source, 'core-manifest.json'), manifest);
    prepare(next);
    assert.throws(() => activate(next), error => error.status === 1 && /publish-activation/.test(error.stderr)
      && /发布已尝试/.test(error.stderr));
    assert.deepEqual(await readFile(join(f.directory, 'activation.json')), previous);
    assert.deepEqual(activeCore(f), expected);
    assert.deepEqual(JSON.parse(await readFile(join(f.directory, 'activation.next'), 'utf8')), activationRecord(next));
    await holder.stop(); holder = undefined;
    assert.deepEqual(activeCore(f), expected, 'releasing the pin does not apply a retained slot');
    assert.deepEqual(JSON.parse(await readFile(join(f.directory, 'activation.next'), 'utf8')), activationRecord(next));
    assert.match(activate(next), /^activated\r?\n/);
    assert.deepEqual(activeCore(next), activationRecord(next));
    await assert.rejects(readFile(join(f.directory, 'activation.next')), { code: 'ENOENT' });
  } finally { if (holder) await holder.stop(); cleanup(f); }
});

test('显式激活：安装锁和唯一工作槽拒绝占用、硬链接及目录，保留原对象', { timeout: 30000 }, async () => {
  for (const name of ['setup.lock', 'activation.next']) for (const kind of ['occupied', 'hardlink', 'directory']) {
    const f = await activationFixture();
    let holder;
    try {
      prepare(f);
      const path = join(f.directory, name), marker = `preserve ${name} ${kind}`;
      if (name === 'setup.lock') await unlink(path);
      const sentinel = join(f.directory, 'sentinel.txt');
      if (kind === 'occupied') {
        await writeFile(path, marker);
        holder = await boundaryProbe('hold-file', path);
      } else if (kind === 'hardlink') {
        await writeFile(sentinel, marker); await link(sentinel, path);
      } else await mkdir(path);
      const step = name === 'setup.lock' ? 'open-setup-lock' : 'write-activation';
      assert.throws(() => activate(f), error => error.status === 1 && error.stderr.includes(step), `${name} ${kind}`);
      if (holder) { await holder.stop(); holder = undefined; }
      assert.equal(await readFile(join(f.directory, 'activation.json'), 'utf8'), f.activation);
      if (kind === 'directory') assert.deepEqual(await readdir(path), []);
      else assert.equal(await readFile(path, 'utf8'), marker);
      if (kind === 'hardlink') assert.equal(await readFile(sentinel, 'utf8'), marker);
    } finally { if (holder) await holder.stop(); cleanup(f); }
  }
});

test('稳定入口：已准备Core首装与幂等，不激活核心或创建授权', { timeout: 20000 }, async () => {
  const f = await activationFixture();
  const target = join(f.directory, 'launcher/SkylinesLink.Launcher.exe');
  const slot = join(f.directory, 'launcher/launcher.next');
  try {
    const manifest = JSON.parse(f.manifest.toString());
    manifest.files.find(file => file.path === 'desktop/launcher/SkylinesLink.Launcher.exe').path =
      'desktop/launcher/skylineslink.launcher.exe';
    f.manifest = Buffer.from(JSON.stringify(manifest));
    await writeFile(join(f.source, 'core-manifest.json'), f.manifest);
    assert.throws(() => installLauncher(f), error => error.status === 1 && /verify-prepared/.test(error.stderr));
    prepare(f);
    const before = (await readdir(f.directory)).sort();
    assert.equal(launcherStatus(f), 'not-installed');
    assert.deepEqual((await readdir(f.directory)).sort(), before, 'read-only inspection does not create the stable directory');
    await writeFile(dirname(target), 'unrelated file', { flag: 'wx' });
    assert.throws(() => launcherStatus(f), error => error.status === 1 && /launcher-status/.test(error.stderr),
      'a blocked parent is not a missing launcher');
    assert.equal(await readFile(dirname(target), 'utf8'), 'unrelated file');
    await unlink(dirname(target));
    assert.match(installLauncher(f), /^installed\r?\n/);
    const bytes = await readFile(join(f.source, 'desktop/launcher/SkylinesLink.Launcher.exe'));
    assert.deepEqual(await readFile(target), bytes);
    assert.equal(launcherStatus(f), 'matches-core');
    await assert.rejects(readFile(slot), { code: 'ENOENT' });
    await writeFile(slot, 'inert old partial slot');
    assert.match(installLauncher(f), /^already-installed\r?\n/);
    assert.deepEqual(await readFile(target), bytes);
    assert.equal(await readFile(slot, 'utf8'), 'inert old partial slot', 'equal installation does not resume an old work slot');
    assert.equal(await readFile(join(f.directory, 'activation.json'), 'utf8'), f.activation);
    assert.equal((await readdir(f.directory)).includes('connection'), false);
  } finally { cleanup(f); }
});

test('稳定入口：同版来源与准备集不符时拒绝，保留既有入口和未知文件', { timeout: 20000 }, async () => {
  const f = await activationFixture();
  const target = join(f.directory, 'launcher/SkylinesLink.Launcher.exe');
  try {
    prepare(f); installLauncher(f);
    const bytes = await readFile(target);
    const unknown = join(f.directory, 'launcher/user-note.txt');
    await writeFile(unknown, 'preserve this unowned note');
    const conflict = await launcherCandidate(f, JSON.parse(f.manifest.toString()).version, Buffer.concat([bytes, Buffer.from('different-build')]));
    assert.throws(() => installLauncher(conflict), error => error.status === 1 && /verify-prepared/.test(error.stderr));
    assert.deepEqual(await readFile(target), bytes);
    assert.equal(await readFile(unknown, 'utf8'), 'preserve this unowned note');
    await writeFile(join(f.source, 'desktop/launcher/SkylinesLink.Launcher.exe'), bytes);
    await writeFile(join(f.source, 'core-manifest.json'), f.manifest);
    const prepared = join(f.destination, 'desktop/launcher/SkylinesLink.Launcher.exe');
    await writeFile(prepared, 'damaged prepared payload');
    assert.throws(() => installLauncher(f), error => error.status === 1 && /verify-prepared/.test(error.stderr));
    assert.equal(await readFile(prepared, 'utf8'), 'damaged prepared payload', 'installation never repairs a conflicting prepared release');
    assert.deepEqual(await readFile(target), bytes);
    assert.equal(await readFile(unknown, 'utf8'), 'preserve this unowned note');
    assert.equal(await readFile(join(f.directory, 'activation.json'), 'utf8'), f.activation);
    assert.equal((await readdir(f.directory)).includes('connection'), false);
  } finally { cleanup(f); }
});

test('稳定入口：只读pin阻止发布，唯一工作槽仅经显式重试重写', { timeout: 30000 }, async () => {
  const f = await activationFixture();
  const target = join(f.directory, 'launcher/SkylinesLink.Launcher.exe');
  const slot = join(f.directory, 'launcher/launcher.next');
  let holder;
  try {
    prepare(f); installLauncher(f);
    const old = await readFile(target);
    await writeFile(slot, 'half-written inert work');
    holder = await boundaryProbe('hold-read', target);
    assert.match(installLauncher(f), /^already-installed\r?\n/);
    assert.equal(await readFile(slot, 'utf8'), 'half-written inert work');
    const payload = Buffer.from('Synthetic new-version launcher bytes, never executed.\n');
    const next = await launcherCandidate(f, '0.2.0-probe', payload);
    prepare(next);
    assert.equal(launcherStatus(next), 'different');
    assert.throws(() => installLauncher(next), error => error.status === 1 && /publish-launcher/.test(error.stderr) &&
      /启动器和使用它的客户端/.test(error.stderr));
    assert.deepEqual(await readFile(target), old);
    assert.deepEqual(await readFile(slot), payload, 'a real failed publication leaves the one flushed candidate slot');
    await holder.stop(); holder = undefined;
    assert.equal(launcherStatus(next), 'different', 'releasing a reader does not automatically publish its retained slot');
    assert.deepEqual(await readFile(target), old);
    holder = await boundaryProbe('hold-file', join(f.directory, 'setup.lock'));
    assert.throws(() => installLauncher(next), error => error.status === 1 && /open-setup-lock/.test(error.stderr));
    assert.deepEqual(await readFile(slot), payload);
    await holder.stop(); holder = undefined;
    await unlink(slot);
    const sentinel = join(f.directory, 'launcher-slot-sentinel.txt');
    await writeFile(sentinel, 'preserve linked sentinel'); await link(sentinel, slot);
    assert.throws(() => installLauncher(next), error => error.status === 1 && /write-launcher/.test(error.stderr));
    assert.equal(await readFile(sentinel, 'utf8'), 'preserve linked sentinel');
    await unlink(slot); await mkdir(slot);
    assert.throws(() => installLauncher(next), error => error.status === 1 && /write-launcher/.test(error.stderr));
    assert.deepEqual(await readdir(slot), []);
    await rmdir(slot); await writeFile(slot, 'partial interrupted copy');
    assert.match(installLauncher(next), /^installed\r?\n/);
    assert.deepEqual(await readFile(target), payload);
    assert.equal(launcherStatus(next), 'matches-core');
    await assert.rejects(readFile(slot), { code: 'ENOENT' });
    assert.equal(await readFile(join(f.directory, 'activation.json'), 'utf8'), f.activation);
    assert.equal((await readdir(f.directory)).includes('connection'), false);
  } finally { if (holder) await holder.stop(); cleanup(f); }
});

test('稳定入口NativeAOT实进程：运行中拒绝替换，EOF收束后显式更新并重启', {
  timeout: 60000,
  skip: launcherKind !== 'nativeaot' ? '稳定入口仅安装单文件NativeAOT；当前managed测试形态明确跳过实进程安装' : false,
}, async () => {
  const f = await activationFixture({ nativeLauncher: launcher });
  const target = join(f.directory, 'launcher/SkylinesLink.Launcher.exe');
  const slot = join(f.directory, 'launcher/launcher.next');
  let run;
  try {
    prepare(f); activate(f); installLauncher(f);
    const active = await readFile(join(f.directory, 'activation.json'));
    // Only this owned fixture's readiness file is removed; a previous PID can
    // never be treated as proof that the next stable-entry process is ready.
    await unlink(join(f.directory, 'fixture-ready.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
    run = start({ ...f, core: f.destination, manifestSha256: hash(f.manifest) }, { entryPath: target });
    const ready = await run.ready;
    assert.deepEqual(ready.args.slice(0, 8), ['--transport', 'stdio', '--profile', 'Probe.With_Id', '--environment', f.environment,
      '--core-manifest-sha256', hash(f.manifest)]);
    // This case measures installation, execution-image occupancy and restart.
    // The separate full-chain tests qualify the current history-reader ABI;
    // an explicitly supplied historical AOT input is not a current product Core.
    assert.match(installLauncher(f), /^already-installed\r?\n/);
    const original = await readFile(target);
    // An overlay byte changes only this fixture's copied executable. Its build
    // identity remains historical; this is an update-mechanism probe, not a new product build.
    const payload = Buffer.concat([original, Buffer.from([0x53])]);
    const next = await launcherCandidate(f, '0.2.0-probe', payload);
    prepare(next);
    assert.throws(() => installLauncher(next), error => error.status === 1 && /publish-launcher/.test(error.stderr));
    assert.deepEqual(await readFile(target), original);
    assert.deepEqual(await readFile(slot), payload);
    assert.equal(launcherStatus(next), 'different');
    process.kill(ready.pid, 0); process.kill(ready.grandchild, 0);
    const bytes = Buffer.from([0, 10, 13, 0xe4, 0xb8, 0xad, 0xff]);
    run.child.stdin.end(bytes);
    assert.equal((await within(run.exit))[0], 23);
    assert.deepEqual(Buffer.concat(run.output), bytes, 'the pinned old session remains usable after a refused update');
    await requireGone(ready.pid); await requireGone(ready.grandchild);
    run = undefined;
    assert.equal(launcherStatus(next), 'different', 'ending the process does not apply a retained launcher slot');
    assert.match(installLauncher(next), /^installed\r?\n/);
    assert.equal(launcherStatus(next), 'matches-core');
    assert.deepEqual(await readFile(target), payload);
    await assert.rejects(readFile(slot), { code: 'ENOENT' });
    assert.deepEqual(await readFile(join(f.directory, 'activation.json')), active, 'stable entry installation does not switch the active Core');
    activate(next);
    await unlink(join(f.directory, 'fixture-ready.json'));
    run = start({ ...next, core: next.destination, manifestSha256: hash(next.manifest) }, { entryPath: target });
    const restarted = await run.ready;
    assert.equal(restarted.args[7], hash(next.manifest));
    const echo = Buffer.from('stable fixture restarted through explicit Core activation\n');
    run.child.stdin.end(echo);
    assert.equal((await within(run.exit))[0], 23);
    assert.deepEqual(Buffer.concat(run.output), echo);
    await requireGone(restarted.pid); await requireGone(restarted.grandchild);
    run = undefined;
    assert.equal((await readdir(f.directory)).includes('connection'), false);
  } finally {
    if (run) {
      if (run.child.exitCode === null && run.child.signalCode === null) run.child.kill();
      await within(run.exit);
    }
    cleanup(f);
  }
});

test('首次初始化：首装、幂等、同活动值修复入口与已准备目录作为来源', { timeout: 30000 }, async () => {
  const f = await activationFixture();
  const record = join(f.directory, 'activation.json');
  const target = join(f.directory, 'launcher/SkylinesLink.Launcher.exe');
  try {
    await unlink(record);
    assert.equal((await readdir(f.directory)).includes('releases'), false);
    assert.match(initializeCore(f), /^initialized\r?\n/);
    assert.deepEqual(activeCore(f), activationRecord(f));
    assert.equal(launcherStatus(f), 'matches-core');
    const active = await readFile(record), entry = await readFile(target);
    const payloads = ['core-manifest.json', ...JSON.parse(f.manifest.toString()).files.map(file => file.path)];
    const prepared = await Promise.all(payloads.map(path => readFile(join(f.destination, path))));
    assert.match(initializeCore(f), /^already-initialized\r?\n/);
    assert.deepEqual(await readFile(record), active);
    assert.deepEqual(await readFile(target), entry);
    await unlink(target);
    assert.match(initializeCore(f), /^entry-repaired\r?\n/);
    assert.deepEqual(await readFile(record), active, 'repairing the missing entry never republishes the matching active record');
    assert.deepEqual(await readFile(target), entry);
    await unlink(record);
    assert.match(initializeCore({ ...f, source: f.destination }), /^initialized\r?\n/);
    for (let i = 0; i < payloads.length; i++)
      assert.deepEqual(await readFile(join(f.destination, payloads[i])), prepared[i], 'source equal to prepared destination is never self-truncated');
    assert.deepEqual(activeCore(f), activationRecord(f));
    await assert.rejects(readFile(join(f.directory, 'activation.next')), { code: 'ENOENT' });
    await assert.rejects(readFile(join(f.directory, 'launcher/launcher.next')), { code: 'ENOENT' });
    const damaged = join(f.destination, 'desktop/setup/SkylinesLink.Setup.exe');
    const bytes = await readFile(damaged); bytes[0] ^= 1; await writeFile(damaged, bytes);
    const beforeFailure = await readFile(record);
    assert.throws(() => initializeCore(f), error => error.status === 1 && /verify-prepared/.test(error.stderr) &&
      /本次未尝试发布固定入口/.test(error.stderr) && /本次未尝试发布核心激活记录/.test(error.stderr));
    assert.deepEqual(await readFile(record), beforeFailure);
    assert.deepEqual(await readFile(target), entry);
    assert.deepEqual(await readFile(damaged), bytes, 'a matching active tuple cannot excuse or silently repair corrupt prepared bytes');
    assert.equal((await readdir(f.directory)).includes('connection'), false);
  } finally { cleanup(f); }
});

test('首次初始化：不同、损坏、目录或链接活动记录先拒，保留所有业务文件', { timeout: 30000 }, async () => {
  for (const kind of ['different', 'same-version-other-hash', 'bad-json', 'directory', 'hardlink', 'dangling-junction']) {
    const f = await activationFixture();
    const record = join(f.directory, 'activation.json');
    const target = join(f.directory, 'launcher/SkylinesLink.Launcher.exe');
    const slot = join(f.directory, 'launcher/launcher.next');
    let junction;
    try {
      let content = f.activation;
      let sentinel;
      if (kind === 'same-version-other-hash') content = JSON.stringify({ ...activationRecord(f), coreManifestSha256: '0'.repeat(64) });
      else if (kind === 'bad-json') content = '{unfinished';
      if (kind === 'directory') { await unlink(record); await mkdir(record); }
      else if (kind === 'dangling-junction') {
        await unlink(record);
        await symlink(join(f.directory, 'missing-target'), record, 'junction');
        junction = await readlink(record);
      }
      else if (kind === 'hardlink') {
        sentinel = join(f.directory, 'activation-sentinel.json');
        content = JSON.stringify(activationRecord(f));
        await writeFile(sentinel, content); await unlink(record); await link(sentinel, record);
      } else await writeFile(record, content);
      await mkdir(dirname(target)); await writeFile(target, 'preserve stable entry'); await writeFile(slot, 'preserve inert slot');
      assert.throws(() => initializeCore(f), error => error.status === 1 && /inspect-existing-activation/.test(error.stderr) &&
        /本次未尝试发布固定入口/.test(error.stderr) && /本次未尝试发布核心激活记录/.test(error.stderr), kind);
      if (kind === 'directory') assert.deepEqual(await readdir(record), []);
      else if (junction) assert.equal(await readlink(record), junction);
      else assert.equal(await readFile(record, 'utf8'), content);
      if (sentinel) assert.equal(await readFile(sentinel, 'utf8'), content);
      assert.equal(await readFile(target, 'utf8'), 'preserve stable entry');
      assert.equal(await readFile(slot, 'utf8'), 'preserve inert slot');
      assert.equal((await readdir(f.directory)).includes('releases'), false, 'early refusal creates no requested release tree');
      assert.equal((await readdir(f.directory)).includes('connection'), false);
    } finally {
      if (junction) await rmdir(record);
      cleanup(f);
    }
  }
});

test('首次初始化：入口发布或激活工作槽失败保留真实阶段，释放后仅显式重试完成', { timeout: 30000 }, async () => {
  for (const point of ['entry-publication', 'activation-slot']) {
    const f = await activationFixture();
    const record = join(f.directory, 'activation.json');
    const target = join(f.directory, 'launcher/SkylinesLink.Launcher.exe');
    const entrySlot = join(f.directory, 'launcher/launcher.next');
    const activationSlot = join(f.directory, 'activation.next');
    let holder;
    try {
      await unlink(record);
      const expected = await readFile(join(f.source, 'desktop/launcher/SkylinesLink.Launcher.exe'));
      if (point === 'entry-publication') {
        await mkdir(dirname(target)); await writeFile(target, 'old incomplete entry');
        holder = await boundaryProbe('hold-read', target);
      } else {
        await writeFile(activationSlot, 'occupied activation slot');
        holder = await boundaryProbe('hold-file', activationSlot);
      }
      const step = point === 'entry-publication' ? /publish-launcher/ : /write-activation/;
      assert.throws(() => initializeCore(f), error => error.status === 1 && step.test(error.stderr) &&
        /固定入口发布已尝试/.test(error.stderr) && /本次未尝试发布核心激活记录/.test(error.stderr));
      execFileSync(setup, ['verify-core', f.destination], { windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
      await assert.rejects(readFile(record), { code: 'ENOENT' });
      if (point === 'entry-publication') {
        assert.equal(await readFile(target, 'utf8'), 'old incomplete entry');
        assert.deepEqual(await readFile(entrySlot), expected);
      } else assert.deepEqual(await readFile(target), expected, 'the entry really published before activation slot admission failed');
      await holder.stop(); holder = undefined;
      await assert.rejects(readFile(record), { code: 'ENOENT' });
      if (point === 'activation-slot') assert.equal(await readFile(activationSlot, 'utf8'), 'occupied activation slot');
      assert.match(initializeCore(f), /^initialized\r?\n/);
      assert.deepEqual(activeCore(f), activationRecord(f));
      assert.equal(launcherStatus(f), 'matches-core');
      await assert.rejects(readFile(entrySlot), { code: 'ENOENT' });
      await assert.rejects(readFile(activationSlot), { code: 'ENOENT' });
      assert.equal((await readdir(f.directory)).includes('connection'), false);
    } finally { if (holder) await holder.stop(); cleanup(f); }
  }
});

test('首次初始化：锁争用不写业务，后来选中的不同核心不能被旧请求重试回退', { timeout: 30000 }, async () => {
  const f = await activationFixture();
  const record = join(f.directory, 'activation.json');
  const target = join(f.directory, 'launcher/SkylinesLink.Launcher.exe');
  const slot = join(f.directory, 'launcher/launcher.next');
  let holder;
  try {
    await unlink(record);
    holder = await boundaryProbe('hold-file', join(f.directory, 'setup.lock'));
    assert.throws(() => initializeCore(f), error => error.status === 32 && /open-setup-lock/.test(error.stderr) &&
      /本次未尝试发布固定入口/.test(error.stderr) && /本次未尝试发布核心激活记录/.test(error.stderr));
    const busyFiles = await readdir(f.directory);
    assert.equal(busyFiles.includes('releases'), false); assert.equal(busyFiles.includes('launcher'), false);
    assert.equal(busyFiles.includes('activation.json'), false); assert.equal(busyFiles.includes('connection'), false);
    await holder.stop(); holder = undefined;
    const original = await readFile(join(f.source, 'desktop/launcher/SkylinesLink.Launcher.exe'));
    const later = await launcherCandidate(f, '0.2.0-probe', Buffer.concat([original, Buffer.from('later-selection')]));
    assert.match(initializeCore(later), /^initialized\r?\n/);
    const selected = await readFile(record), installed = await readFile(target);
    await writeFile(join(f.source, 'desktop/launcher/SkylinesLink.Launcher.exe'), original);
    await writeFile(join(f.source, 'core-manifest.json'), f.manifest);
    await writeFile(slot, 'old inert retry must not win');
    assert.throws(() => initializeCore(f), error => error.status === 1 && /inspect-existing-activation/.test(error.stderr) &&
      /本次未尝试发布固定入口/.test(error.stderr) && /本次未尝试发布核心激活记录/.test(error.stderr));
    assert.deepEqual(await readFile(record), selected);
    assert.deepEqual(activeCore(f), activationRecord(later));
    assert.deepEqual(await readFile(target), installed);
    assert.equal(await readFile(slot, 'utf8'), 'old inert retry must not win');
    assert.deepEqual(await readdir(join(f.directory, 'releases')), ['0.2.0-probe']);
    assert.equal((await readdir(f.directory)).includes('connection'), false);
  } finally { if (holder) await holder.stop(); cleanup(f); }
});
