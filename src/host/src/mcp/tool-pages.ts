import { createHash } from 'node:crypto';
import { ProtocolError, ProtocolErrorCode, type ListToolsResult, type Tool } from '@modelcontextprotocol/server';
import { controlTransportProfile } from '@skylineslink/contracts';
import type { Capability } from '../catalog/catalog.ts';
import { measureJson } from '../shared/json-budget.ts';
import { probeLimits } from '../shared/limits.ts';

export const maximumToolPageBytes = probeLimits.messageBytes;
const preferredToolPageBytes = 41 * 1024;
const pagesByCatalogue = new WeakMap<readonly Capability[], ReadonlyMap<string | undefined, ListToolsResult>>();

export function toolAnnotations(effect: Capability['effect']): NonNullable<Tool['annotations']> {
  return { readOnlyHint: effect === 'read', destructiveHint: effect !== 'read', idempotentHint: effect === 'read', openWorldHint: false };
}

function objectSchema(schema: Capability['inputSchema']): Tool['inputSchema'] {
  // MCP requires an object root even when every declared branch already requires an object.
  return { type: 'object', ...schema } as Tool['inputSchema'];
}

function buildPages(catalogue: readonly Capability[]): ReadonlyMap<string | undefined, ListToolsResult> {
  const fingerprint = createHash('sha256');
  const groups: Tool[][] = [[]];
  // Account for the SDK's response metadata and leave room for the echoed JSON-RPC ID.
  const cursorLength = 32;
  const envelopeBytes = measureJson({ jsonrpc: '2.0', id: 0,
    result: { tools: [], nextCursor: 'a'.repeat(cursorLength), _meta: {} } }, probeLimits);
  const overhead = envelopeBytes + controlTransportProfile.maximumOutputMetadataBytes - 2;
  let used = 0;
  for (const capability of catalogue) {
    const tool: Tool = { name: capability.toolName, description: capability.description,
      inputSchema: objectSchema(capability.inputSchema), outputSchema: objectSchema(capability.outputSchema),
      annotations: toolAnnotations(capability.effect) };
    measureJson(tool, probeLimits);
    const encoded = JSON.stringify(tool);
    fingerprint.update(encoded);
    const bytes = Buffer.byteLength(encoded, 'utf8') + 1;
    if (bytes + overhead > maximumToolPageBytes) throw new Error('单个工具的完整描述超出传输上限。');
    // Keep an indivisible schema on its own page when it exceeds the normal grouping size.
    if (used > 0 && used + bytes + overhead > preferredToolPageBytes) { groups.push([]); used = 0; }
    groups[groups.length - 1]!.push(tool);
    used += bytes;
  }
  const revision = fingerprint.digest('hex').slice(0, 20);
  const next = (index: number) => revision + index.toString(16).padStart(cursorLength - revision.length, '0');
  return new Map(groups.map((tools, index) => [index === 0 ? undefined : next(index),
    { tools, ...(index + 1 < groups.length ? { nextCursor: next(index + 1) } : {}) }]));
}

export function toolPage(catalogue: readonly Capability[], cursor?: string): ListToolsResult {
  let pages = pagesByCatalogue.get(catalogue);
  if (!pages) { pages = buildPages(catalogue); pagesByCatalogue.set(catalogue, pages); }
  const page = pages.get(cursor);
  if (!page) throw new ProtocolError(ProtocolErrorCode.InvalidParams, '工具目录游标无效，请从第一页开始。');
  return { ...page, tools: [...page.tools] };
}
