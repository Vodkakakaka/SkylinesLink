import { requireContract, schemaIds, type RoadDefinitionQueryV14, type RoadDefinitionResultV17 } from '@skylineslink/contracts';
import { GameClientError } from './game-client.ts';
import { validReadScope } from './read-scope.ts';
import { isLowerHex256 } from './auth-proof.ts';

type Endpoint = RoadDefinitionQueryV14['start'];
type Attachment = Extract<RoadDefinitionResultV17, { kind: 'observed' }>['startAttachment'];

export function readRoadDefinitionQuery(value: unknown): RoadDefinitionQueryV14 {
  requireContract(schemaIds.RoadDefinitionQueryV14, value);
  const query = value as RoadDefinitionQueryV14;
  const { scope, asset, start, end } = query;
  if (!validReadScope(scope) || asset.index === 0 && asset.version === 0 ||
      !insideEdge(start) || !insideEdge(end) || sameEndpoint(start, end))
    throw new GameClientError('INVALID_ARGUMENT', '道路需要当前加载的确切资产、两个不同端点及有效边中参数。');
  return structuredClone(query);
}

function insideEdge(endpoint: Endpoint): boolean {
  if (endpoint.kind !== 'edge') return true;
  const position = Math.fround(endpoint.curvePosition);
  return position > 0 && position < 1;
}

function sameEndpoint(a: Endpoint, b: Endpoint): boolean {
  if (a.kind === 'ground') return b.kind === 'ground' && a.x === b.x && a.z === b.z;
  if (b.kind === 'ground' || a.index !== b.index || a.version !== b.version) return false;
  return a.kind === 'node' ? b.kind === 'node' : b.kind === 'edge' && a.curvePosition === b.curvePosition;
}

function matchesEndpoint(requested: Endpoint, attachment: Attachment, point: readonly number[]): boolean {
  if (requested.kind === 'ground')
    return attachment === null && point[0] === Math.fround(requested.x) && point[2] === Math.fround(requested.z);
  return attachment !== null && attachment.index === requested.index && attachment.version === requested.version &&
    attachment.curvePosition === (requested.kind === 'node' ? null : Math.fround(requested.curvePosition));
}

function elevationOffset(endpoint: Endpoint): number {
  return endpoint.kind === 'ground' ? Math.fround(endpoint.elevationOffset ?? 0) : 0;
}

function matchesSplitBoundary(point: readonly number[], expected: readonly number[], preserveHeight: boolean): boolean {
  const x = point[0]! - expected[0]!;
  const y = preserveHeight ? point[1]! - expected[1]! : 0;
  const z = point[2]! - expected[2]!;
  return Math.fround(x * x + y * y + z * z) <= Math.fround(0.0025);
}

export function requireRoadDefinitionResult(query: RoadDefinitionQueryV14, value: unknown, instanceId?: string): RoadDefinitionResultV17 {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '原生道路定义与原资产、端点或加载范围不符。');
  try { requireContract(schemaIds.RoadDefinitionResultV17, value); }
  catch { throw invalid(); }
  const result = value as RoadDefinitionResultV17;
  if (result.kind === 'unavailable') return result;
  const { scope, asset, startAttachment, endAttachment, tangentIntersection, curve, length, split } = result;
  const wantsVersion = query.includeCandidateVersion === true;
  const wantsValidation = wantsVersion || query.includeEdgeValidation === true;
  const wantsLanes = wantsVersion || query.includeLanes === true;
  const wantsGeometry = wantsValidation || wantsLanes || query.includeGeometry === true;
  const wantsCost = wantsVersion || query.includeCost === true;
  const wantsComposition = wantsGeometry || wantsCost || query.includeComposition === true;
  const wantsEdges = wantsComposition || query.includeEdges === true;
  const wantsNodes = wantsEdges || query.includeNodes === true;
  if (scope.instanceId !== query.scope.instanceId || scope.generation !== query.scope.generation ||
      instanceId !== undefined && scope.instanceId !== instanceId ||
      asset.index !== query.asset.index || asset.version !== query.asset.version || asset.nativeId !== query.asset.nativeId ||
      result.startElevationOffset !== elevationOffset(query.start) || result.endElevationOffset !== elevationOffset(query.end) ||
      (result.candidateVersion !== undefined) !== wantsVersion ||
      length <= 0 || Boolean(split) !== (query.includeSplit === true || wantsNodes) ||
      tangentIntersection?.x !== query.tangentIntersection?.x || tangentIntersection?.z !== query.tangentIntersection?.z ||
      !matchesEndpoint(query.start, startAttachment, curve[0]!) || !matchesEndpoint(query.end, endAttachment, curve[3]!))
    throw invalid();
  let completeCandidate = false;
  if (split?.kind === 'observed') {
    const { segments, nodes } = split;
    if (Boolean(nodes) !== wantsNodes || segments.some(part => part.length <= 0) ||
        !matchesSplitBoundary(segments[0]!.curve[0]!, curve[0]!, startAttachment !== null || result.startElevationOffset !== 0) ||
        !matchesSplitBoundary(segments.at(-1)!.curve[3]!, curve[3]!, endAttachment !== null || result.endElevationOffset !== 0)) throw invalid();
    if (nodes?.kind === 'observed') {
      if (nodes.points.length !== segments.length + 1 || Boolean(nodes.edges) !== wantsEdges) throw invalid();
      const used = new Set<number>();
      for (const [i, point] of nodes.points.entries()) {
        const source = i === 0 ? startAttachment : i === segments.length ? endAttachment : null;
        const anchor = source?.curvePosition === null ? source : null;
        if (anchor?.index !== point.original?.index || anchor?.version !== point.original?.version ||
            (i > 0 && !matchesSplitBoundary(point.position, segments[i - 1]!.curve[3]!, true)) ||
            (i < segments.length && !matchesSplitBoundary(point.position, segments[i]!.curve[0]!, true))) throw invalid();
        if (source) used.add(source.index);
      }
      for (const node of nodes.related) {
        if (used.has(node.index)) throw invalid();
        used.add(node.index);
      }
      if (nodes.edges?.kind === 'observed') {
        const anchors = new Map<number, { version: number; position: readonly number[] }>();
        if (startAttachment?.curvePosition != null)
          anchors.set(startAttachment.index, { version: startAttachment.version, position: nodes.points[0]!.position });
        if (endAttachment?.curvePosition != null) {
          if (anchors.has(endAttachment.index)) throw invalid();
          anchors.set(endAttachment.index, { version: endAttachment.version, position: nodes.points.at(-1)!.position });
        }
        const { replacements, composition } = nodes.edges;
        const isReplacement = (reference: { index: number; version: number }) =>
          replacements?.some(({ original }) => original.index === reference.index && original.version === reference.version) === true;
        if (nodes.edges.parts.length !== segments.length || Boolean(composition) !== wantsComposition ||
            (replacements?.length ?? 0) !== anchors.size)
          throw invalid();
        const relatedEdges = new Map(nodes.edges.related.map(edge => [edge.index, edge.version]));
        if (relatedEdges.size !== nodes.edges.related.length) throw invalid();
        for (const replacement of replacements ?? []) {
          const { index, version } = replacement.original;
          const anchor = anchors.get(index);
          if (!anchor || anchor.version !== version || relatedEdges.get(index) !== version ||
              replacement.pieces.some(piece => piece.length <= 0) ||
              !matchesSplitBoundary(replacement.pieces[0]!.curve[3]!, anchor.position, true) ||
              !matchesSplitBoundary(replacement.pieces[1]!.curve[0]!, anchor.position, true)) throw invalid();
          anchors.delete(index);
        }
        const attached = (n: number) => n === 0 && startAttachment !== null || n === segments.length && endAttachment !== null;
        for (const [i, part] of nodes.edges.parts.entries()) {
          if (part.length <= 0 || Math.min(part.startNode, part.endNode) !== i || Math.max(part.startNode, part.endNode) !== i + 1)
            throw invalid();
          const start = nodes.points[part.startNode]!;
          const end = nodes.points[part.endNode]!;
          if (!matchesSplitBoundary(part.curve[0]!, start.position, attached(part.startNode)) ||
              !matchesSplitBoundary(part.curve[3]!, end.position, attached(part.endNode))) throw invalid();
        }
        if (composition?.kind === 'observed') {
          if (composition.parts.length !== nodes.edges.parts.length || composition.parts.some(part => part.edgeWidth <= 0) ||
              Boolean(composition.geometry) !== wantsGeometry || Boolean(composition.roadBodyCost) !== wantsCost ||
              Boolean(composition.constructionQuote) !== wantsCost) throw invalid();
          const geometry = composition.geometry;
          if (geometry?.kind === 'observed') {
            if (geometry.parts.length !== nodes.edges.parts.length || Boolean(geometry.edgeValidation) !== wantsValidation ||
                Boolean(geometry.lanePreview) !== wantsLanes ||
                geometry.parts.some(part => part.min[0]! >= part.max[0]! || part.min[1]! > part.max[1]! || part.min[2]! >= part.max[2]!))
              throw invalid();
            const validation = geometry.edgeValidation;
            if (validation?.kind === 'observed') {
              type EdgeIdentity = typeof validation.issues[number]['source'];
              const identity = (edge: EdgeIdentity, source: boolean): string | undefined => {
                switch (edge.kind) {
                  case 'candidate': return edge.part < geometry.parts.length ? `candidate:${edge.part}` : undefined;
                  case 'replacement': return isReplacement(edge.original)
                    ? `replacement:${edge.original.index}:${edge.piece}` : undefined;
                  case 'existing': {
                    const version = relatedEdges.get(edge.index);
                    return (!source && version === undefined || version === edge.version) && !isReplacement(edge)
                      ? `existing:${edge.index}:${edge.version}` : undefined;
                  }
                }
              };
              for (const issue of validation.issues) {
                const source = identity(issue.source, true);
                const against = issue.against && identity(issue.against, false);
                if (!source || issue.against && (!against || source === against)) throw invalid();
              }
            }
            const lanes = geometry.lanePreview;
            if (lanes?.kind === 'observed') {
              const pathCount = geometry.parts.length;
              if (lanes.parts.length < pathCount || lanes.parts.length > pathCount + (replacements?.length ?? 0) * 2)
                throw invalid();
              const seen = new Set<number>();
              let totalLanes = 0;
              for (const [index, part] of lanes.parts.entries()) {
                const replacement = part.replacement;
                if (index < pathCount ? replacement !== undefined : !replacement || !isReplacement(replacement.original))
                  throw invalid();
                if (replacement) {
                  const key = replacement.original.index * 2 + replacement.piece;
                  if (seen.has(key)) throw invalid();
                  seen.add(key);
                }
                totalLanes += part.lanes.length;
                if (totalLanes > 128 || part.lanes.some(lane => lane.length <= 0 || lane.edgeSpan[0] === lane.edgeSpan[1] ||
                    new Set(lane.uses).size !== lane.uses.length ||
                    (lane.publicOnly !== null) !== lane.uses.includes('road') ||
                    (lane.twoWay !== null) !== (lane.uses.includes('road') || lane.uses.includes('track')))) throw invalid();
              }
            }
          }
          const cost = composition.roadBodyCost;
          if (cost?.kind === 'observed' && (cost.parts.length !== nodes.edges.parts.length ||
              cost.parts.reduce((total, part) => total + part, 0) !== cost.subtotal)) throw invalid();
          const quote = composition.constructionQuote;
          if (quote?.kind === 'observed') {
            if (cost?.kind !== 'observed' || quote.related.length !== nodes.edges.related.length) throw invalid();
            let debits = cost.subtotal;
            let credits = 0;
            for (const { edge, amount } of quote.related) {
              if (relatedEdges.get(edge.index) !== edge.version ||
                  amount !== 0 && isReplacement(edge)) throw invalid();
              relatedEdges.delete(edge.index);
              if (amount >= 0) debits += amount;
              else credits -= amount;
            }
            if (debits > 0x7fffffff || credits > 0x7fffffff || quote.netAmount !== debits - credits ||
                quote.covered !== (Math.max(0, quote.treasury) >= quote.netAmount)) throw invalid();
            completeCandidate = geometry?.kind === 'observed' && geometry.edgeValidation?.kind === 'observed' &&
              geometry.lanePreview?.kind === 'observed' &&
              geometry.lanePreview.parts.length === geometry.parts.length + (replacements?.length ?? 0) * 2;
          }
        }
      }
    }
  }
  if (wantsVersion && (completeCandidate
    ? result.candidateVersion == null || !isLowerHex256(result.candidateVersion)
    : result.candidateVersion !== null)) throw invalid();
  return result;
}
