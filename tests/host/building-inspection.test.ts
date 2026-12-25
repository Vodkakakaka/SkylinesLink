import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { PassThrough } from 'node:stream';
import { randomBytes } from 'node:crypto';
import { Client, StreamableHTTPClientTransport } from '@modelcontextprotocol/client';
import type { CallToolResult, JSONRPCMessage, Transport } from '@modelcontextprotocol/server';
import { capabilities, type BuildingInspection, type BuildingInspectionQuery } from '../../contracts/ts/index.ts';
import { copyBuildingInspectionQuery, requireBuildingInspection } from '../../src/host/src/game-client/building-inspection-result.ts';
import { readObjectNameQuery, requireObjectNameResult } from '../../src/host/src/game-client/object-name-result.ts';
import { GameClientError, type GameClient } from '../../src/host/src/game-client/game-client.ts';
import { DiscoveredGameClient } from '../../src/host/src/game-client/discovered-game-client.ts';
import { bindGameRead } from '../../src/host/src/game-client/game-read.ts';
import type { PipeConnection } from '../../src/host/src/game-client/named-pipe-client.ts';
import { startHttpHost } from '../../src/host/src/mcp/transports/http.ts';
import { startStdioHost } from '../../src/host/src/mcp/transports/stdio.ts';
import { measureJson } from '../../src/host/src/shared/json-budget.ts';
import { probeLimits } from '../../src/host/src/shared/limits.ts';

type Observed = Extract<BuildingInspection, { kind: 'observed' }>;

test('普通 MCP 道路定义拒绝换档、换资产及与请求不一致的曲线端点', async () => {
  const request = { scope: { instanceId: 'road-fixture', generation: '4' },
    asset: { index: 34, version: 2, nativeId: 'RoadPrefab/TwoLane' },
    start: { kind: 'ground', x: 4.1, z: 18 }, end: { kind: 'ground', x: 76, z: 18 } };
  const observed = { kind: 'observed', scope: request.scope, asset: request.asset,
    startAttachment: null, endAttachment: null, startElevationOffset: 0, endElevationOffset: 0, tangentIntersection: null, split: null,
    curve: [[Math.fround(4.1), 32, 18], [28, 37, 18], [52, 39, 18], [76, 40, 18]], length: 72.4 };
  let response: unknown = observed;
  let expected: Record<string, unknown> = request;
  const { client, close } = await connect(true, true, { call: async (id, revision, args) => {
    assert.equal(id, 'network.road.definition.get');
    assert.equal(revision, '17');
    assert.deepEqual(args, expected);
    return response;
  }, close: async () => {} });
  try {
    const get = (args: Record<string, unknown> = request) => client.callTool({ name: 'skylines_road_definition_get', arguments: args });
    assert.deepEqual((await get()).structuredContent, observed);
    response = { kind: 'unavailable', reason: 'ROAD_MODE_UNAVAILABLE' };
    assert.deepEqual((await get()).structuredContent, response);
    for (const invalid of [
      { scope: { ...request.scope, generation: '3' } },
      { asset: { ...request.asset, version: 1 } },
      { curve: [[8, 32, 18], ...observed.curve.slice(1)] },
    ]) {
      response = { ...observed, ...invalid };
      const result = await get();
      assert.equal(result.isError, true);
      assert.equal((result.structuredContent as { error?: { code: string } } | undefined)?.error?.code, 'INVALID_GAME_RESULT');
    }
    const duplicatePoint = await get({ ...request, end: request.start });
    assert.equal((duplicatePoint.structuredContent as { error?: { code: string } } | undefined)?.error?.code, 'INVALID_ARGUMENT');
    const wantsSplit = { ...request, includeSplit: true };
    const part = { curve: observed.curve, length: observed.length };
    expected = wantsSplit;
    response = { ...observed, split: { kind: 'observed', segments: [part], nodes: null } };
    assert.deepEqual((await get(wantsSplit)).structuredContent, response);
    response = observed;
    assert.equal((await get(wantsSplit)).isError, true);
    response = { ...observed, split: { kind: 'unavailable', reason: 'SPLIT_INPUT_UNSUPPORTED' } };
    assert.deepEqual((await get(wantsSplit)).structuredContent, response);
    const elevated = { ...wantsSplit, start: { ...request.start, elevationOffset: 12.3 },
      end: { ...request.end, elevationOffset: -8 } };
    expected = elevated;
    const raisedCurve = [[Math.fround(4.1), 44.3, 18], ...observed.curve.slice(1, 3), [76, 32, 18]];
    const elevatedResult = { ...observed, startElevationOffset: Math.fround(12.3), endElevationOffset: -8, curve: raisedCurve,
      split: { kind: 'observed', segments: [{ ...part, curve: raisedCurve }], nodes: null } };
    response = elevatedResult;
    assert.deepEqual((await get(elevated)).structuredContent, response);
    response = { ...elevatedResult, startElevationOffset: 0 };
    assert.equal((await get(elevated)).isError, true);
    response = { ...elevatedResult, split: { ...elevatedResult.split, segments: [part] } };
    assert.equal((await get(elevated)).isError, true);
    const start = { kind: 'node', index: 52, version: 4 };
    const end = { kind: 'edge', index: 80, version: 2, curvePosition: 0.42 };
    const tangentIntersection = { x: 28, z: 44 };
    const snapped = { ...request, start, end, tangentIntersection };
    expected = snapped;
    const endAttachment = { index: 80, version: 2, curvePosition: Math.fround(end.curvePosition) };
    const withAttachments = { ...observed, tangentIntersection, length: 230,
      startAttachment: { index: 52, version: 4, curvePosition: null }, endAttachment };
    response = withAttachments;
    assert.deepEqual((await get(snapped)).structuredContent, withAttachments);
    for (const invalid of [{ endAttachment: null }, { endAttachment: { ...endAttachment, curvePosition: 0.5 } },
      { startAttachment: { ...withAttachments.startAttachment, version: 3 } }, { tangentIntersection: null }]) {
      response = { ...withAttachments, ...invalid };
      assert.equal((await get(snapped)).isError, true);
    }
    const joined = { ...wantsSplit, start };
    const joinedResult = { ...observed, startAttachment: withAttachments.startAttachment,
      split: { kind: 'observed', segments: [part], nodes: null } };
    expected = joined;
    response = joinedResult;
    assert.deepEqual((await get(joined)).structuredContent, joinedResult);
    response = { ...joinedResult, split: { kind: 'observed', nodes: null, segments: [
      { ...part, curve: [[Math.fround(4.1), 33, 18], ...part.curve.slice(1)] },
    ] } };
    assert.equal((await get(joined)).isError, true);
    expected = { ...snapped, includeSplit: true };
    response = { ...withAttachments, split: joinedResult.split };
    assert.deepEqual((await get(expected)).structuredContent, response);
    response = { ...withAttachments, split: { ...joinedResult.split, segments: [
      { ...part, curve: [...part.curve.slice(0, 3), [76, 41, 18]] },
    ] } };
    assert.equal((await get(expected)).isError, true);
    const middle = { ...snapped, includeEdges: true };
    expected = middle;
    const middleNodes = { kind: 'observed', related: [{ index: 81, version: 3 }],
      points: [{ position: observed.curve[0], original: { index: 52, version: 4 } }, { position: observed.curve[3], original: null }],
      edges: { kind: 'unavailable', reason: 'EDGE_GRAPH_UNSUPPORTED' } };
    response = { ...withAttachments, split: { ...joinedResult.split, nodes: middleNodes } };
    assert.deepEqual((await get(middle)).structuredContent, response);
    response = { ...withAttachments, split: { ...joinedResult.split, nodes: { ...middleNodes,
      points: [middleNodes.points[0], { ...middleNodes.points[1], original: { index: 80, version: 2 } }],
    } } };
    assert.equal((await get(middle)).isError, true);
    response = { ...withAttachments, split: { ...joinedResult.split, nodes: { ...middleNodes,
      related: [{ index: 80, version: 2 }],
    } } };
    assert.equal((await get(middle)).isError, true);
    const wantsNodes = { ...request, start, includeNodes: true };
    expected = wantsNodes;
    const points = [
      { position: observed.curve[0], original: { index: 52, version: 4 } },
      { position: observed.curve[3], original: null },
    ];
    const nodes = { kind: 'observed', points, related: [{ index: 81, version: 3 }], edges: null };
    response = { ...joinedResult, split: { ...joinedResult.split, nodes } };
    assert.deepEqual((await get(wantsNodes)).structuredContent, response);
    for (const invalid of [
      null,
      { ...nodes, points: points.slice(1) },
      { ...nodes, points: [{ ...points[0], original: { index: 52, version: 3 } }, points[1]] },
      { ...nodes, related: [{ index: 52, version: 4 }] },
      { ...nodes, points: [points[0], { ...points[1], position: [76, 44, 18] }] },
    ]) {
      response = { ...joinedResult, split: { ...joinedResult.split, nodes: invalid } };
      assert.equal((await get(wantsNodes)).isError, true);
    }
    response = { ...joinedResult, split: { ...joinedResult.split, nodes: { kind: 'unavailable', reason: 'NODE_GRAPH_UNSUPPORTED' } } };
    assert.deepEqual((await get(wantsNodes)).structuredContent, response);
    const wantsEdges = { ...request, start, includeEdges: true, includeNodes: false };
    expected = wantsEdges;
    const edgePart = { startNode: 1, endNode: 0, curve: [...observed.curve].reverse(), length: 72.4 };
    const edges = { kind: 'observed', parts: [edgePart], related: [{ index: 90, version: 3 }], composition: null };
    response = { ...joinedResult, split: { ...joinedResult.split, nodes: { ...nodes, edges } } };
    assert.deepEqual((await get(wantsEdges)).structuredContent, response);
    for (const invalid of [
      null,
      { ...edges, parts: [{ ...edgePart, startNode: 0 }] },
      { ...edges, parts: [{ ...edgePart, curve: observed.curve }] },
      { ...edges, parts: [{ ...edgePart, endNode: 2 }] },
      { ...edges, related: [{ index: 90, version: 3 }, { index: 90, version: 4 }] },
    ]) {
      response = { ...joinedResult, split: { ...joinedResult.split, nodes: { ...nodes, edges: invalid } } };
      assert.equal((await get(wantsEdges)).isError, true);
    }
    response = { ...joinedResult, split: { ...joinedResult.split, nodes: {
      ...nodes, edges: { kind: 'unavailable', reason: 'EDGE_OUTPUT_UNCONFIRMED' },
    } } };
    assert.deepEqual((await get(wantsEdges)).structuredContent, response);
    const wantsComposition = { ...request, start, includeComposition: true };
    expected = wantsComposition;
    const partWidths = { edgeWidth: 16, startWidth: 18, endWidth: 20 };
    const composition = { kind: 'observed', parts: [partWidths], geometry: null, roadBodyCost: null, constructionQuote: null };
    response = { ...joinedResult, split: { ...joinedResult.split, nodes: { ...nodes, edges: { ...edges, composition } } } };
    assert.deepEqual((await get(wantsComposition)).structuredContent, response);
    for (const invalid of [
      null,
      { ...composition, parts: [partWidths, partWidths] },
      { ...composition, parts: [{ ...partWidths, edgeWidth: 0 }] },
    ]) {
      response = { ...joinedResult, split: { ...joinedResult.split, nodes: {
        ...nodes, edges: { ...edges, composition: invalid },
      } } };
      assert.equal((await get(wantsComposition)).isError, true);
    }
    response = { ...joinedResult, split: { ...joinedResult.split, nodes: {
      ...nodes, edges: { ...edges, composition: { kind: 'unavailable', reason: 'COMPOSITION_NOT_INITIALIZED' } },
    } } };
    assert.deepEqual((await get(wantsComposition)).structuredContent, response);
    const wantsGeometry = { ...request, start, includeGeometry: true };
    expected = wantsGeometry;
    const bounds = { min: [0, 29, 10], max: [82, 42, 26] };
    const geometry = { kind: 'observed', parts: [bounds], edgeValidation: null, lanePreview: null };
    for (const candidate of [geometry, { kind: 'unavailable', reason: 'GEOMETRY_GRAPH_UNSUPPORTED' }]) {
      response = { ...joinedResult, split: { ...joinedResult.split, nodes: {
        ...nodes, edges: { ...edges, composition: { ...composition, geometry: candidate } },
      } } };
      assert.deepEqual((await get(wantsGeometry)).structuredContent, response);
    }
    for (const invalid of [null, { ...geometry, parts: [bounds, bounds] },
      { ...geometry, parts: [{ ...bounds, min: [108, 29, 10] }] }]) {
      response = { ...joinedResult, split: { ...joinedResult.split, nodes: {
        ...nodes, edges: { ...edges, composition: { ...composition, geometry: invalid } },
      } } };
      assert.equal((await get(wantsGeometry)).isError, true);
    }
    const wantsValidation = { ...request, start, includeEdgeValidation: true };
    expected = wantsValidation;
    const issue = { source: { kind: 'candidate', part: 0 }, code: 'OverlapExisting', severity: 'error', position: [18, 29, 18],
      against: { kind: 'existing', index: 85, version: 3 } };
    const validation = { kind: 'observed', issues: [issue] };
    const withValidation = (edgeValidation: unknown) => ({ ...joinedResult, split: { ...joinedResult.split, nodes: {
      ...nodes, edges: { ...edges, composition: { ...composition, geometry: { ...geometry, edgeValidation } } },
    } } });
    for (const candidate of [validation, { ...validation, issues: [] }, { kind: 'unavailable', reason: 'EDGE_VALIDATION_SOURCE_BUSY' }]) {
      response = withValidation(candidate);
      assert.deepEqual((await get(wantsValidation)).structuredContent, response);
    }
    for (const invalid of [null, { ...validation, issues: [{ ...issue, source: { kind: 'candidate', part: 1 } }] },
      { ...validation, issues: [{ ...issue, against: { kind: 'candidate', part: 0 } }] }]) {
      response = withValidation(invalid);
      assert.equal((await get(wantsValidation)).isError, true);
    }
    const wantsLanes = { ...request, start, includeEdgeValidation: true, includeLanes: true };
    expected = wantsLanes;
    const lane = { curve: edgePart.curve, length: 72.4, edgeSpan: [1, 0], uses: ['road'],
      master: false, virtual: false, twoWay: false, publicOnly: true };
    const lanePart = { lanes: [lane] };
    const lanePreview = { kind: 'observed', parts: [lanePart] };
    for (const candidate of [lanePreview, { kind: 'unavailable', reason: 'LANE_INPUT_UNSUPPORTED' },
      null, { ...lanePreview, parts: [lanePart, lanePart] },
      { ...lanePreview, parts: [{ lanes: [{ ...lane, edgeSpan: [0, 0] }] }] },
      { ...lanePreview, parts: [{ lanes: [{ ...lane, uses: ['pedestrian'] }] }] }]) {
      response = { ...joinedResult, split: { ...joinedResult.split, nodes: { ...nodes, edges: { ...edges,
        composition: { ...composition, geometry: { ...geometry, edgeValidation: validation, lanePreview: candidate } },
      } } } };
      const received = await get(wantsLanes);
      if (candidate === lanePreview || candidate?.kind === 'unavailable') assert.deepEqual(received.structuredContent, response);
      else assert.equal(received.isError, true);
    }
    const notInterior = await get({ ...snapped, end: { ...end, curvePosition: 0.99999999999 } });
    assert.equal((notInterior.structuredContent as { error?: { code: string } } | undefined)?.error?.code, 'INVALID_ARGUMENT');
  } finally { await close(); }
});

test('道路边中接入按原边方向返回两段候选并核对接点', async () => {
  const scope = { instanceId: 'road-split-fixture', generation: '4' };
  const asset = { index: 34, version: 2, nativeId: 'RoadPrefab/TwoLane' };
  const old = { index: 80, version: 2 };
  const endAttachment = { ...old, curvePosition: 0.5 };
  const request = { scope, asset, start: { kind: 'ground', x: 4, z: 18 }, end: { kind: 'edge', ...endAttachment }, includeEdges: true };
  const curve = [[4, 32, 18], [28, 37, 18], [52, 39, 18], [76, 40, 18]];
  const segment = { curve, length: 72.4 };
  const pieces = [
    { length: 30, curve: [[76, 34, -11], [76, 36, 0], [76, 38, 8], curve[3]] },
    { length: 26, curve: [curve[3], [76, 40, 27], [76, 40, 36], [76, 40, 44]] },
  ];
  const splitEdges = { kind: 'observed', parts: [{ ...segment, startNode: 0, endNode: 1 }],
    related: [old], replacements: [{ original: old, pieces }], composition: null };
  const withSplitEdges = (edges: unknown) => ({
    kind: 'observed', scope, asset, ...segment, startAttachment: null, endAttachment,
    startElevationOffset: 0, endElevationOffset: 0, tangentIntersection: null,
    split: { kind: 'observed', segments: [segment], nodes: { kind: 'observed', related: [],
      points: [{ position: curve[0], original: null }, { position: curve[3], original: null }], edges } },
  });
  let response: ReturnType<typeof withSplitEdges> & { candidateVersion?: string | null } = withSplitEdges(splitEdges);
  const { client, close } = await connect(true, true, { call: async () => response, close: async () => {} });
  const get = (options = {}) => client.callTool({ name: 'skylines_road_definition_get',
    arguments: { ...request, ...options } });
  try {
    assert.deepEqual((await get()).structuredContent, response);
    const { replacements, ...withoutPieces } = splitEdges;
    for (const invalid of [
      withoutPieces,
      { ...splitEdges, related: [{ ...old, version: old.version + 1 }] },
      { ...splitEdges, replacements: [{ original: old, pieces: [...pieces].reverse() }] },
      { ...splitEdges, replacements: [{ original: old, pieces: [{ ...pieces[0], length: 0 }, pieces[1]] }] },
      { ...splitEdges, parts: [{ ...splitEdges.parts[0], curve: [...curve.slice(0, 3), [76, 41, 18]] }] },
    ]) {
      response = withSplitEdges(invalid);
      assert.equal((await get()).isError, true);
    }
    response = withSplitEdges({ ...splitEdges, composition: { kind: 'unavailable', reason: 'COMPOSITION_GRAPH_UNSUPPORTED' } });
    assert.deepEqual((await get({ includeComposition: true })).structuredContent, response);

    const replacement = { original: old, piece: 0 };
    const issue = { source: { kind: 'candidate', part: 0 }, code: 'OverlapExisting', severity: 'error', position: curve[3],
      against: { kind: 'replacement', ...replacement } };
    const lane = { ...pieces[0], edgeSpan: [1, 0], uses: ['road'],
      master: false, virtual: false, twoWay: false, publicOnly: false };
    const laneParts = [
      { lanes: [] },
      { lanes: [lane], replacement },
      { lanes: [], replacement: { original: old, piece: 1 } },
    ];
    const composition = { kind: 'observed', parts: [{ edgeWidth: 16, startWidth: 16, endWidth: 20 }],
      geometry: { kind: 'observed', parts: [{ min: [0, 28, 10], max: [82, 43, 30] }],
        edgeValidation: { kind: 'observed', issues: [issue] }, lanePreview: { kind: 'observed', parts: laneParts } },
      roadBodyCost: { kind: 'observed', parts: [500], subtotal: 500 },
      constructionQuote: { kind: 'observed', netAmount: 500, treasury: 400, covered: false,
        simulationFrame: 42, related: [{ edge: old, amount: 0 }] },
    };
    const further = { includeCost: true, includeEdgeValidation: true, includeLanes: true };
    response = withSplitEdges({ ...splitEdges, composition });
    assert.deepEqual((await get(further)).structuredContent, response);
    const regenerated = { index: 82, version: 3 };
    for (const [source, against, accepted] of [
      [{ kind: 'replacement', ...replacement }, issue.source, true],
      [{ kind: 'existing', ...regenerated }, issue.against, true],
      [{ kind: 'existing', ...regenerated, version: 7 }, null, false],
      [{ kind: 'existing', ...old }, null, false],
      [{ kind: 'replacement', ...replacement }, issue.against, false],
    ] as const) {
      response = withSplitEdges({ ...splitEdges, related: [old, regenerated], composition: { ...composition,
        constructionQuote: { ...composition.constructionQuote, related: [...composition.constructionQuote.related,
          { edge: regenerated, amount: 0 }] },
        geometry: { ...composition.geometry, edgeValidation: { kind: 'observed', issues: [{ ...issue, source, against }] } },
      } });
      const result = await get(further);
      if (accepted) assert.deepEqual(result.structuredContent, response);
      else assert.equal(result.isError, true);
    }
    response = withSplitEdges({ ...splitEdges, composition: { ...composition,
      constructionQuote: { ...composition.constructionQuote, netAmount: 501, related: [{ edge: old, amount: 1 }] },
    } });
    assert.equal((await get(further)).isError, true);
    for (const against of [
      { ...issue.against, piece: 2 }, { ...issue.against, original: { ...old, version: 1 } }, { kind: 'existing', ...old },
    ]) {
      response = withSplitEdges({ ...splitEdges, composition: { ...composition, geometry: { ...composition.geometry,
        edgeValidation: { kind: 'observed', issues: [{ ...issue, against }] },
      } } });
      assert.equal((await get(further)).isError, true);
    }
    for (const parts of [
      [], [laneParts[0], laneParts[1], laneParts[1]], [...laneParts].reverse(),
      [laneParts[0], laneParts[1], { lanes: [], replacement: { original: { ...old, version: 1 }, piece: 1 } }],
    ]) {
      response = withSplitEdges({ ...splitEdges, composition: { ...composition, geometry: { ...composition.geometry,
        lanePreview: { kind: 'observed', parts },
      } } });
      assert.equal((await get(further)).isError, true);
    }
    response = withSplitEdges({ ...splitEdges, composition: { ...composition, geometry: { ...composition.geometry,
      lanePreview: { kind: 'observed', parts: laneParts.slice(0, 2) },
    } } });
    assert.deepEqual((await get(further)).structuredContent, response);
    const incomplete = response;
    const complete = withSplitEdges({ ...splitEdges, composition });
    const version = { includeCandidateVersion: true };
    for (const [fixture, accepted] of [
      [{ ...incomplete, candidateVersion: null }, true],
      [{ ...complete, candidateVersion: 'a'.repeat(64) }, true],
      [complete, false],
      [{ ...complete, candidateVersion: 'A'.repeat(64) }, false],
      [{ ...complete, candidateVersion: null }, false],
      [{ ...incomplete, candidateVersion: 'a'.repeat(64) }, false],
    ] as const) {
      response = fixture;
      const result = await get(version);
      if (accepted) assert.deepEqual(result.structuredContent, response);
      else assert.equal(result.isError, true);
    }
  } finally { await close(); }
});

test('道路报价绑定既有边，保留退款并核当前资金覆盖', async () => {
  const scope = { instanceId: 'road-quote-fixture', generation: '8' };
  const asset = { index: 34, version: 2, nativeId: 'RoadPrefab/TwoLane' };
  const start = { index: 52, version: 4 };
  const request = { scope, asset, start: { kind: 'node', ...start }, end: { kind: 'ground', x: 80, z: 18 }, includeCost: true };
  const curve = [[0, 32, 18], [26, 32, 18], [54, 32, 18], [80, 32, 18]];
  const part = { curve, length: 80 };
  const original = { index: 90, version: 3 };
  const width = { edgeWidth: 16, startWidth: 16, endWidth: 16 };
  const cost = { kind: 'observed', subtotal: 540, parts: [540] };
  const related = [{ edge: original, amount: -50 }];
  const quote = { kind: 'observed', netAmount: 490, treasury: 489, covered: false, simulationFrame: 1000, related };
  const withCosts = (roadBodyCost: unknown, constructionQuote: unknown) => ({
    kind: 'observed', scope, asset, ...part, startAttachment: { ...start, curvePosition: null },
    endAttachment: null, startElevationOffset: 0, endElevationOffset: 0, tangentIntersection: null,
    split: { kind: 'observed', segments: [part], nodes: {
      kind: 'observed', related: [],
      points: [{ position: curve[0], original: start }, { position: curve[3], original: null }],
      edges: { kind: 'observed', parts: [{ ...part, startNode: 0, endNode: 1 }], related: [original],
        composition: { kind: 'observed', parts: [width], geometry: null, roadBodyCost, constructionQuote } },
    } },
  });
  let response = withCosts(cost, quote);
  const { client, close } = await connect(true, true, { call: async (id, revision, args) => {
    assert.equal(id, 'network.road.definition.get');
    assert.equal(revision, '17');
    assert.deepEqual(args, request);
    return response;
  }, close: async () => {} });
  try {
    const get = () => client.callTool({ name: 'skylines_road_definition_get', arguments: request });
    for (const candidate of [quote, { ...quote, treasury: 490, covered: true },
      { kind: 'unavailable', reason: 'QUOTE_ATTACHMENT_COST_UNCONFIRMED' }]) {
      response = withCosts(cost, candidate);
      assert.deepEqual((await get()).structuredContent, response);
    }
    const missingCost = { kind: 'unavailable', reason: 'COST_SOURCE_UNAVAILABLE' };
    response = withCosts(missingCost, { kind: 'unavailable', reason: 'QUOTE_BODY_UNAVAILABLE' });
    assert.deepEqual((await get()).structuredContent, response);
    response = withCosts(missingCost, quote);
    assert.equal((await get()).isError, true);
    for (const invalid of [null, { ...cost, parts: [540, 0] }, { ...cost, subtotal: 0 }]) {
      response = withCosts(invalid, quote);
      assert.equal((await get()).isError, true);
    }
    for (const invalid of [null, { ...quote, netAmount: 540 }, { ...quote, covered: true },
      { ...quote, related: [] }, { ...quote, related: [{ ...related[0], edge: { index: 90, version: 2 } }] }]) {
      response = withCosts(cost, invalid);
      assert.equal((await get()).isError, true);
    }
  } finally { await close(); }
});
const vectors = JSON.parse(readFileSync(new URL('../../contracts/fixtures/building-inspection-cases.json', import.meta.url), 'utf8')) as { name: string; json: string }[];
const sample = (name: string) => JSON.parse(vectors.find(row => row.name === `building/${name}`)!.json);
const query = (): BuildingInspectionQuery => sample('exact-query');
const facts = (): Observed => sample('observed-zero-base-cost');
const invalid = (input: unknown, requested = query()) => assert.throws(() => requireBuildingInspection(requested, input, 'building-fixture'),
  error => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');

test('建筑观察绑定完整对象和scope，保持基础元数据、unknown及直接前缀口径', () => {
  const value = facts(); assert.equal(requireBuildingInspection(query(), value, 'building-fixture'), value);
  assert.equal(value.building.nativeLabel.value, '北岸风力站');
  assert.equal(value.prefab.name.value, '风力发电机');
  const unknown = sample('unknown-fields'); assert.equal(requireBuildingInspection(query(), unknown), unknown);
  for (const reason of ['DELETED', 'PREVIEW', 'NOT_BUILDING'] as const) {
    const unsupported = { kind: 'unsupported' as const, scope: value.scope, object: value.object, reason };
    assert.equal(requireBuildingInspection(query(), unsupported), unsupported);
  }
  for (const reason of ['CONTEXT_MISMATCH', 'ENTITY_UNAVAILABLE', 'SCOPE_CHANGED', 'NO_SELECTION', 'SELECTION_SOURCE_NOT_READY'] as const) {
    const unavailable = { kind: 'unavailable' as const, reason }; assert.equal(requireBuildingInspection(query(), unavailable), unavailable);
  }
  invalid({ ...value, object: { ...value.object, version: 8 } });
  invalid({ ...value, object: { ...value.object, index: 43 } });
  invalid({ ...value, scope: { ...value.scope, instanceId: 'another-world' } });
  invalid({ ...value, scope: { ...value.scope, generation: '3' } });
  invalid({ ...value, selectionSource: 'selectedInfo' });
  invalid({ ...value, relationLimit: 16 });
  invalid({ ...value, selectionSourceUpdatedFrame: 40 });
  invalid({ ...value, prefab: { ...value.prefab, baseConstructionCost: { value: 0, reason: 'MISSING_COMPONENT' } } });
  invalid({ ...value, prefab: { ...value.prefab, lotCells: { width: 3, depth: null, reason: null } } });
  invalid({ ...value, prefab: { ...value.prefab, prefabLocalBounds: { ...value.prefab.prefabLocalBounds, min: [20, 0, 0] } } });
  invalid({ ...value, building: { ...value.building, roadEdgeExists: true } });
  invalid({ ...value, building: { ...value.building, nativeLabel: { value: '北岸风力站', reason: 'MISSING_VALUE' } } });
  invalid({ ...value, building: { ...value.building, roadEdge: { index: 0, version: 0 } } });
  invalid({ ...value, relations: { ...value.relations, subObjects: { ...value.relations.subObjects, complete: false } } });
  invalid({ ...value, relations: { ...value.relations, subNets: { present: true, length: 20, returned: 0, entries: [], complete: false, reason: 'LIMIT' } } });
  const maximum = sample('maximum-escaped-result') as Observed;
  const requested: BuildingInspectionQuery = { target: { kind: 'entityRef', ref: { ...maximum.scope, ...maximum.object } }, relationLimit: 16 };
  assert.equal(requireBuildingInspection(requested, maximum), maximum);
  assert(Buffer.byteLength(JSON.stringify(maximum)) <= 16 * 1024);
  measureJson({ jsonrpc: '2.0', id: '\0'.repeat(128), result: { structuredContent: maximum,
    content: [{ type: 'text', text: JSON.stringify(maximum) }] } }, probeLimits);
});

test('请求冻结保留四项身份、版本和limit，拒绝不规范加载代次', () => {
  const original = query(); const copy = copyBuildingInspectionQuery(original);
  assert.notEqual(copy, original); assert.notEqual(copy.target, original.target);
  assert.deepEqual(copy, original);
  for (const generation of ['0', '01', '-1', '9223372036854775808']) {
    const target = original.target; assert.equal(target.kind, 'entityRef'); if (target.kind !== 'entityRef') throw new Error('fixture');
    assert.throws(() => copyBuildingInspectionQuery({ target: { kind: 'entityRef', ref: { ...target.ref, generation } } }),
      error => error instanceof GameClientError && error.code === 'INVALID_ARGUMENT');
  }
});

test('发现连接保留原selector，原生返回不能借参数别名更换对象或换城', async () => {
  const connection: PipeConnection = { pipeName: 'fixture', profileId: 'reader', profileInstanceId: '1'.repeat(32), token: 't'.repeat(64),
    instanceId: 'building-fixture', environmentId: 'test', authorityEpoch: 1, grantEpoch: 1,
    coreManifestSha256: 'c'.repeat(64), productVersion: '0.0.1', contractVersion: '2' };
  let returned: unknown = facts(); let discoveries = 0;
  const read = bindGameRead(capabilities.find(item => item.id === 'buildings.inspect')!)!;
  const game = new DiscoveredGameClient({ environment: 'test', profile: 'reader', userProfile: 'fixture-profile', coreManifestSha256: connection.coreManifestSha256 }, {
    discover: async () => { discoveries++; return connection; }, connect: async () => ({ connection, usage: { closed: false },
      call: async (_id, _revision, args) => {
        const mutable = args as { target: { ref: { version: number } } }; mutable.target.ref.version = 99;
        return returned;
      }, close: async () => {} }),
  });
  try {
    assert.deepEqual(await read(game, query(), new AbortController().signal), facts());
    returned = { ...facts(), object: { index: 42, version: 99 } };
    await assert.rejects(read(game, query(), new AbortController().signal),
      error => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
    assert.equal(discoveries, 1);
  } finally { await game.close(); }
});

async function connect(http: boolean, modern: boolean, game: GameClient, control = false) {
  const client = new Client({ name: 'building-inspection-fixture', version: '1' },
    { capabilities: {}, versionNegotiation: { mode: modern ? { pin: '2026-07-28' } : 'legacy' } });
  let close: () => Promise<void>; let transport: Transport;
  if (http) {
    const token = randomBytes(32).toString('hex');
    const host = await startHttpHost({ game, port: 0,
      authorization: { token, profileId: 'reader', scopes: control ? ['read', 'control'] : ['read'] } });
    transport = new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } });
    close = () => host.close();
  } else {
    const input = new PassThrough(), output = new PassThrough(); let buffer = '';
    transport = { start: async () => {}, send: async message => { input.write(JSON.stringify(message) + '\n'); }, close: async () => { input.end(); } };
    output.once('close', () => transport.onclose?.());
    output.on('data', (chunk: Buffer) => {
      buffer += chunk.toString('utf8'); assert(buffer.length <= probeLimits.messageBytes * 2);
      for (let end = buffer.indexOf('\n'); end >= 0; end = buffer.indexOf('\n')) {
        const line = buffer.slice(0, end); buffer = buffer.slice(end + 1); transport.onmessage?.(JSON.parse(line) as JSONRPCMessage);
      }
    });
    const host = startStdioHost({ game }, input, output); close = () => host.close();
  }
  try { await client.connect(transport); return { client, close }; }
  catch (error) { await client.close(); await close(); throw error; }
}

test('原生资产目录由普通客户端展开组，保留登记槽并拒绝跨组或错页回包', async () => {
  const scope = { instanceId: 'placement-catalogue', generation: '2' };
  const group = { index: 18, version: 7 };
  const toolbarGroup = { ref: group, itemKind: 'toolbarGroup', name: '城市服务', nativeId: 'UIToolbarGroupPrefab/CityServices',
    locked: false, lotCells: null, baseObjectCost: null, defaultNetworkCost: null, content: null };
  const building = { ...toolbarGroup, ref: { index: 42, version: 3 }, itemKind: 'building', name: '风力发电',
    nativeId: 'BuildingPrefab/Wind%20Turbine', lotCells: { width: 2, depth: 3 }, baseObjectCost: 25000,
    content: { source: 'paradoxMods', prerequisites: [
      { kind: 'content', ref: { index: 50, version: 1 }, dlcId: 7, modId: null, requiresAccount: false, available: false },
      { kind: 'mod', ref: { index: 51, version: 1 }, dlcId: null, modId: '1024', requiresAccount: null, available: null },
    ] } };
  const next = { offset: 1, membership: '18:7:2:2:3:2' };
  const roots = { kind: 'page', scope, group: null, offset: 0, totalSlots: 1, entries: [toolbarGroup], next: null };
  const first = { ...roots, group, totalSlots: 2, entries: [building], next };
  const second = { ...first, offset: next.offset, entries: [{ ...toolbarGroup, ref: null, itemKind: 'unavailable',
    name: null, nativeId: null, locked: null }], next: null };
  const changed = { kind: 'unavailable', reason: 'CONTENT_CHANGED' };
  let published: unknown = roots;
  let expected = { scope, group: null as typeof group | null, page: null as typeof next | null };
  const { client, close } = await connect(false, true, { call: async (id, revision, args) => {
    assert.equal(id, 'assets.placement.list');
    assert.equal(revision, '4');
    assert.deepEqual(args, expected);
    return published;
  }, close: async () => {} });
  try {
    const list = () => client.callTool({ name: 'skylines_placement_assets_list', arguments: expected });
    assert.deepEqual((await list()).structuredContent, roots);
    expected = { ...expected, group };
    published = first;
    assert.deepEqual((await list()).structuredContent, first);
    expected = { ...expected, page: next };
    for (const response of [second, changed]) {
      published = response;
      assert.deepEqual((await list()).structuredContent, response);
    }
    for (const response of [{ ...second, group: { ...group, version: 8 } }, { ...second, offset: 0 },
      { ...second, scope: { ...scope, generation: '3' } }]) {
      published = response;
      const invalid = await list();
      assert.equal(invalid.isError, true);
      assert.equal((invalid.structuredContent as { error: { code: string } }).error.code, 'INVALID_GAME_RESULT');
    }
  } finally { await client.close(); await close(); }
});

for (const http of [false, true]) test(`建筑前置检查 ${http ? 'HTTP' : 'stdio'} 绑定资产标识与场址并保留未知表面`, async () => {
  const request = { scope: { instanceId: 'placement-fixture', generation: '3' },
    asset: { index: 42, version: 4, nativeId: 'BuildingPrefab/Primary%20School' }, point: { x: -13.5, z: 28 } };
  const observed = { kind: 'observed', ...request, locked: false, uniqueness: 'notPlaced',
    content: 'prerequisitePresent', placementModes: ['ground', 'roadside'], requiresPedestrian: true,
    tile: { state: 'owned', ref: { index: 6, version: 2 } },
    terrain: { state: 'sampled', height: 12.5, normal: { x: 0, y: 1, z: 0 } }, waterDepth: null,
    template: { kind: 'resolved', distinctPrefabs: 4, rootAttachments: 2, rootSubnets: 1, rootAreas: 0,
      contentPrerequisitePresent: true } };
  let response: unknown = observed;
  const { client, close } = await connect(http, true, { call: async (id, revision, args) => {
    assert.equal(id, 'buildings.placement.preflight');
    assert.equal(revision, '2');
    assert.deepEqual(args, request);
    return response;
  }, close: async () => {} });
  try {
    const preflight = () => client.callTool({ name: 'skylines_building_placement_preflight', arguments: request });
    assert.deepEqual((await preflight()).structuredContent, observed);
    response = { ...observed, template: { kind: 'unavailable', reason: 'REFERENCE_UNAVAILABLE' } };
    assert.deepEqual((await preflight()).structuredContent, response);
    response = { kind: 'unavailable', reason: 'ASSET_ID_CHANGED' };
    assert.deepEqual((await preflight()).structuredContent, response);
    for (const invalid of [
      { ...observed, asset: { ...observed.asset, nativeId: 'BuildingPrefab/Other' } },
      { ...observed, point: { ...observed.point, x: -14 } },
      { ...observed, scope: { ...observed.scope, generation: '4' } },
      { ...observed, tile: { state: 'multipleTiles', ref: observed.tile.ref } },
      { ...observed, terrain: { ...observed.terrain, state: 'unavailable' } },
      { ...observed, template: { ...observed.template, distinctPrefabs: 0 } },
    ]) {
      response = invalid;
      const reply = await preflight();
      assert.equal(reply.isError, true);
      assert.equal((reply.structuredContent as { error: { code: string } }).error.code, 'INVALID_GAME_RESULT');
    }
  } finally { await client.close(); await close(); }
});

test('迁移定义保留确切原建筑与三维姿态，拒绝旧代次和错误原对象', async () => {
  const request = { scope: { instanceId: 'relocation-fixture', generation: '5' }, building: { index: 65, version: 3 },
    pose: { x: -8.2, z: 23.1, headingDegrees: 180 } };
  const position = [Math.fround(request.pose.x), 11, Math.fround(request.pose.z)];
  const observed = { kind: 'observed', ...request,
    from: { position: [position[0]!, 9, position[2]!], rotation: [0, 0, 0, 1] },
    to: { position, rotation: [0, 1, 0, 0] } };
  const name = 'skylines_building_relocation_definition_get';
  let response: unknown = observed;
  let forwarded = 0;
  let includeRootValidation = false;
  const argumentsForRead = () => includeRootValidation ? { ...request, includeRootValidation: true } : request;
  const { client, close } = await connect(false, true, { call: async (id, revision, args) => {
    forwarded++;
    assert.equal(id, 'buildings.relocation.definition.get');
    assert.equal(revision, '2');
    assert.deepEqual(args, argumentsForRead());
    return response;
  }, close: async () => {} });
  try {
    const get = () => client.callTool({ name, arguments: argumentsForRead() });
    const staleGeneration = await client.callTool({ name, arguments: { ...request, scope: { ...request.scope, generation: '05' } } });
    assert.equal(staleGeneration.isError, true);
    assert.equal(forwarded, 0);
    assert.deepEqual((await get()).structuredContent, observed);
    response = { kind: 'unavailable', reason: 'BUILDING_NOT_RELOCATABLE' };
    assert.deepEqual((await get()).structuredContent, response);
    for (const invalid of [
      { ...observed, building: { ...request.building, version: 4 } },
      { ...observed, scope: { ...request.scope, generation: '6' } },
      { ...observed, to: { ...observed.to, position: [-8, 11, position[2]] } },
      { ...observed, to: { ...observed.to, rotation: [0, 0, 0, 1] } },
    ]) {
      response = invalid;
      const reply = await get();
      assert.equal(reply.isError, true);
      assert.equal((reply.structuredContent as { error: { code: string } }).error.code, 'INVALID_GAME_RESULT');
    }
    const rootValidation = { kind: 'observed', initialRootCost: 0, treasury: 9000,
      issues: [{ code: 'OverlapExisting', severity: 'error', against: { index: 32, version: 2 } }] };
    response = { ...observed, rootValidation };
    assert.equal((await get()).isError, true);
    includeRootValidation = true;
    assert.deepEqual((await get()).structuredContent, response);
    response = observed;
    assert.equal((await get()).isError, true);
    response = { ...observed, rootValidation: { kind: 'unavailable', reason: 'SOURCE_BUSY' } };
    assert.deepEqual((await get()).structuredContent, response);
  } finally { await client.close(); await close(); }
});

test('普通建筑定义工具保留原生浮点位置、原定朝向和不确定释放', async () => {
  const request = { scope: { instanceId: 'definition-fixture', generation: '5' },
    asset: { index: 65, version: 3, nativeId: 'BuildingPrefab/PowerPlant' },
    pose: { x: -8.2, z: 23.1, headingDegrees: 180 } };
  const observed = { kind: 'observed', ...request,
    position: [Math.fround(request.pose.x), 11, Math.fround(request.pose.z)], rotation: [0, 1, 0, 0],
    netCourses: 1, areaDefinitions: 1, areaNodes: 6,
    definitionBounds: { min: [-12, 9, 20], max: [1, 15, 27], rootBoundsIncluded: true } };
  let response: unknown = observed;
  let forwardedCalls = 0;
  let requestedValidation = false;
  let requestedAreas = false;
  let requestedNetwork = false;
  const requestArgs = () => ({ ...request, ...(requestedValidation ? { includeRootValidation: true } : {}),
    ...(requestedAreas ? { includeAreaValidation: true } : {}),
    ...(requestedNetwork ? { includeNetworkValidation: true } : {}) });
  const { client, close } = await connect(false, true, { call: async (id, revision, args) => {
    forwardedCalls++;
    assert.equal(id, 'buildings.placement.definition.get');
    assert.equal(revision, '5');
    assert.deepEqual(args, requestArgs());
    return response;
  }, close: async () => {} });
  try {
    const get = () => client.callTool({ name: 'skylines_building_definition_get', arguments: requestArgs() });
    const unsafeLegacyArgument = await client.callTool({
      name: 'skylines_building_definition_get', arguments: { ...request, dryRun: false },
    });
    assert.equal(unsafeLegacyArgument.isError, true);
    assert.equal(forwardedCalls, 0);
    assert.deepEqual((await get()).structuredContent, observed);
    response = { kind: 'unavailable', reason: 'RESOURCE_RELEASE_UNCONFIRMED' };
    assert.deepEqual((await get()).structuredContent, response);
    for (const invalid of [
      { ...observed, position: [-8, 11, observed.position[2]] },
      { ...observed, rotation: [0, 0, 0, 0] },
      { ...observed, rotation: [0, 0, 0, 1] },
      { ...observed, pose: { ...observed.pose, headingDegrees: 0 } },
      { ...observed, asset: { ...observed.asset, version: 4 } },
      { ...observed, areaNodes: 1 },
      { ...observed, areaDefinitions: 0 },
      { ...observed, definitionBounds: { ...observed.definitionBounds, min: [0, 9, 20] } },
      { ...observed, definitionBounds: { ...observed.definitionBounds, max: [1, 10, 27] } },
    ]) {
      response = invalid;
      const reply = await get();
      assert.equal(reply.isError, true);
      assert.equal((reply.structuredContent as { error: { code: string } }).error.code, 'INVALID_GAME_RESULT');
    }
    const rootValidation = { kind: 'observed', initialRootCost: 14600, treasury: 91200,
      issues: [{ code: 'AlreadyExists', severity: 'error' }, {
        code: 'OverlapExisting', severity: 'error', position: [-8.2, 11, 23.1], against: { index: 91, version: 2 },
      }] };
    response = { ...observed, rootValidation };
    assert.equal((await get()).isError, true);
    requestedValidation = true;
    assert.deepEqual((await get()).structuredContent, response);
    response = observed;
    assert.equal((await get()).isError, true);
    response = { ...observed, rootValidation: { kind: 'unavailable', reason: 'SOURCE_BUSY' } };
    assert.deepEqual((await get()).structuredContent, response);
    requestedValidation = false;
    const issue = { area: 0, code: 'OverlapExisting', severity: 'warning', role: 'existingAreaAgainstBuilding',
      existingEntity: { index: 91, version: 2 } };
    const areaValidation = { kind: 'observed', areasChecked: 1, trianglesChecked: 3, issues: [issue] };
    response = { ...observed, areaValidation };
    assert.equal((await get()).isError, true);
    requestedAreas = true;
    assert.deepEqual((await get()).structuredContent, response);
    for (const invalid of [observed, ...[
      { ...areaValidation, areasChecked: 0 }, { ...areaValidation, trianglesChecked: 4 },
      { ...areaValidation, issues: [{ ...issue, area: 1 }] },
      { ...areaValidation, issues: [{ ...issue, existingEntity: undefined }] },
    ].map(areaValidation => ({ ...observed, areaValidation }))]) {
      response = invalid;
      const reply = await get();
      assert.equal((reply.structuredContent as { error: { code: string } }).error.code, 'INVALID_GAME_RESULT');
    }
    response = { ...observed, areaValidation: { kind: 'unavailable', reason: 'AREA_INPUT_UNSUPPORTED' } };
    assert.deepEqual((await get()).structuredContent, response);
    requestedAreas = false;
    const roadIssue = { segment: 0, code: 'OverlapExisting', severity: 'error', position: [-8.2, 11, 23.1],
      against: { kind: 'existing', index: 91, version: 2 } };
    const networkValidation = { kind: 'observed', coursesObserved: 1, nodesObserved: 2, segmentsChecked: 1, issues: [roadIssue] };
    response = { ...observed, networkValidation };
    assert.equal((await get()).isError, true);
    requestedNetwork = true;
    assert.deepEqual((await get()).structuredContent, response);
    response = { ...observed, networkValidation: { kind: 'unavailable', reason: 'SOURCE_BUSY' } };
    assert.deepEqual((await get()).structuredContent, response);
    response = { ...observed, networkValidation: { ...networkValidation, nodesObserved: 1, segmentsChecked: 0, issues: [] } };
    assert.deepEqual((await get()).structuredContent, response);
    response = { ...observed, netCourses: 0, networkValidation: { ...networkValidation, coursesObserved: 0,
      nodesObserved: 0, segmentsChecked: 0, issues: [] } };
    assert.deepEqual((await get()).structuredContent, response);
    for (const invalid of [observed, ...[
      { ...networkValidation, coursesObserved: 2 }, { ...networkValidation, segmentsChecked: 2 },
      { ...networkValidation, nodesObserved: 3 }, { ...networkValidation, nodesObserved: 1 },
      { ...networkValidation, issues: [{ ...roadIssue, segment: 1 }] },
      { ...networkValidation, issues: [{ ...roadIssue, against: { kind: 'candidate', segment: 0 } }] },
      { ...networkValidation, issues: [{ ...roadIssue, against: { kind: 'candidate', segment: 1 } }] },
    ].map(networkValidation => ({ ...observed, networkValidation }))]) {
      response = invalid;
      const reply = await get();
      assert.equal((reply.structuredContent as { error: { code: string } }).error.code, 'INVALID_GAME_RESULT');
    }
  } finally { await client.close(); await close(); }
});

for (const http of [false, true]) for (const modern of [false, true]) test(`建筑工具 ${http ? 'HTTP' : 'stdio'} ${modern ? '2026' : '2025'}：普通tools返回同义事实并拒绝伪造`, { timeout: 8000 }, async () => {
  let returned: unknown = facts(); let calls = 0;
  const { client, close } = await connect(http, modern, { call: async (id, revision, args) => {
    assert.equal(id, 'buildings.inspect'); assert.equal(revision, '2'); assert.deepEqual(args, query()); calls++;
    if (returned instanceof Error) throw returned; return returned;
  }, close: async () => {} });
  try {
    const capability = capabilities.find(row => row.id === 'buildings.inspect')!;
    const listed = await client.listTools(); const tool = listed.tools.find(row => row.name === capability.toolName)!;
    assert.equal(tool.annotations?.readOnlyHint, true); assert.equal(tool.annotations?.destructiveHint, false);
    assert.equal(client.getNegotiatedProtocolVersion(), modern ? '2026-07-28' : '2025-11-25');
    const call = () => client.callTool({ name: capability.toolName, arguments: query() as Record<string, unknown> }) as Promise<CallToolResult>;
    for (const value of [facts(), sample('unknown-fields'), { kind: 'unavailable', reason: 'ENTITY_UNAVAILABLE' },
      { kind: 'unavailable', reason: 'SELECTION_SOURCE_NOT_READY' },
      { kind: 'unsupported', reason: 'DELETED', scope: facts().scope, object: facts().object }]) {
      returned = value; const result = await call(); assert.notEqual(result.isError, true);
      assert.deepEqual(result.structuredContent, value); assert.deepEqual(JSON.parse((result.content[0] as { text: string }).text), value);
    }
    returned = { ...facts(), object: { index: 42, version: 8 } };
    const invalid = await call(); assert.equal(invalid.isError, true);
    assert.equal((invalid.structuredContent as { error: { code: string } }).error.code, 'INVALID_GAME_RESULT');
    returned = new GameClientError('UNAUTHORIZED', 'Read was revoked.');
    const denied = await call(); assert.equal(denied.isError, true);
    assert.equal((denied.structuredContent as { error: { code: string } }).error.code, 'UNAUTHORIZED');
    const before = calls;
    const malformed = await client.callTool({ name: capability.toolName, arguments: { target: { kind: 'entityRef', ref: { index: 42, version: 7 } } } });
    assert.equal(malformed.isError, true); assert.equal(calls, before, 'malformed refs never reach the game');
  } finally { await client.close(); await close(); }
});

for (const http of [false, true]) test(`命名目标 ${http ? 'HTTP' : 'stdio'} 保留原请求、实际目标和加载范围`, async () => {
  const request = readObjectNameQuery({ scope: { instanceId: 'naming-fixture', generation: '2' }, object: { index: 42, version: 7 } });
  const street = { kind: 'resolved', scope: request.scope, requested: request.object, target: { index: 99, version: 3 },
    targetType: 'street', streetSegmentSlots: 12, customName: { value: '北岸路', reason: null }, nativeLabel: { value: '北岸路', reason: null } };
  let response: unknown = street;
  let calls = 0;
  const { client, close } = await connect(http, true, { call: async (id, revision, args) => {
    assert.equal(id, 'objects.name.get'); assert.equal(revision, '2'); assert.deepEqual(args, request); calls++;
    return response;
  }, close: async () => {} });
  try {
    const call = () => client.callTool({ name: 'skylines_object_name_get', arguments: { ...request } }) as Promise<CallToolResult>;
    const result = await call();
    assert.deepEqual(result.structuredContent, street);
    assert.deepEqual(JSON.parse((result.content[0] as { text: string }).text), street);

    const vehicle = { ...street, targetType: 'vehicle', streetSegmentSlots: null,
      customName: { value: '海港号', reason: null }, nativeLabel: { value: '海港号', reason: null } };
    response = vehicle;
    assert.deepEqual((await call()).structuredContent, vehicle);

    for (const invalid of [
      { ...street, scope: { ...street.scope, generation: '3' } },
      { ...street, requested: { ...street.requested, version: 8 } },
      { ...street, targetType: 'building', streetSegmentSlots: null },
      { ...street, nativeLabel: { value: '别的名称', reason: null } },
      { ...vehicle, target: { index: 0, version: 0 } },
      { ...vehicle, streetSegmentSlots: 12 },
      { ...vehicle, targetType: 'citizen' },
    ]) {
      response = invalid;
      const failure = await call();
      assert.equal((failure.structuredContent as { error: { code: string } }).error.code, 'INVALID_GAME_RESULT');
    }
    for (const targetType of ['district', 'plant', 'citizen', 'animal']) {
      const direct = { ...street, targetType, target: request.object, streetSegmentSlots: null,
        customName: { value: null, reason: 'UNSET' }, nativeLabel: { value: '原生名称', reason: null } };
      assert.equal(requireObjectNameResult(request, direct, 'naming-fixture'), direct);
    }
    for (const reason of ['STREET_NOT_READY', 'VEHICLE_NOT_READY']) {
      response = { kind: 'unavailable', reason };
      assert.deepEqual((await call()).structuredContent, response);
    }
    const before = calls;
    const malformed = await client.callTool({ name: 'skylines_object_name_get', arguments: {
      ...request, scope: { ...request.scope, generation: '02' },
    } });
    assert.equal(malformed.isError, true);
    assert.equal(calls, before);
  } finally { await client.close(); await close(); }
});

for (const http of [false, true]) test(`命名写入 ${http ? 'HTTP' : 'stdio'} 按原提交键回查并拒绝错误的显示标签`, async () => {
  const request = {
    scope: { instanceId: 'naming-fixture', generation: '2' },
    object: { index: 42, version: 7 },
    expectedTarget: { index: 99, version: 3 },
    name: '北岸路',
    submissionKey: { writeContextId: 'naming-context', requestId: 'rename-street' },
  };
  const acceptance = { submissionKey: request.submissionKey, operationId: 'naming-write', acceptance: 'confirmed' };
  const selector = { kind: 'submissionKey', submissionKey: request.submissionKey };
  const receipt = { submissionKnowledge: 'submitted', reasonCode: 'OBJECT_NAME_VERIFIED',
    readback: { customName: request.name, nativeLabel: request.name } };
  const lookup = {
    kind: 'objectNameFound', operationId: acceptance.operationId, originInstanceId: request.scope.instanceId,
    state: 'succeeded', mayHaveApplied: true, durability: 'durable',
    sourceContext: { ...request.scope, gameState: 'ready', cityId: 'city-fixture' },
    target: { requestedIndex: 42, requestedVersion: 7, targetIndex: 99, targetVersion: 3, name: request.name },
    receipt,
  };
  const response = { selector, result: { kind: 'live', instanceId: request.scope.instanceId, lookup } };
  const { client, close } = await connect(http, true, { call: async (id, revision, args) => {
    if (id === 'objects.name.set') {
      assert.equal(revision, '1');
      assert.deepEqual(args, request);
      return acceptance;
    }
    assert.equal(id, 'operations.get');
    assert.equal(revision, capabilities.find(capability => capability.id === 'operations.get')?.schemaRevision);
    assert.deepEqual(args, { selector, source: 'live' });
    return response;
  }, close: async () => {} }, true);
  try {
    const accepted = await client.callTool({ name: 'skylines_object_name_set', arguments: request });
    assert.deepEqual(accepted.structuredContent, acceptance);
    const read = () => client.callTool({ name: 'skylines_operation_get', arguments: { selector, source: 'live' } });
    assert.deepEqual((await read()).structuredContent, response);
    receipt.readback.nativeLabel = '另一个原生标签';
    const invalid = await read();
    assert.equal(invalid.isError, true);
    assert.equal((invalid.structuredContent as { error: { code: string } }).error.code, 'INVALID_GAME_RESULT');
  } finally { await client.close(); await close(); }
});
