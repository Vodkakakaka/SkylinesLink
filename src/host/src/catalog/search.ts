import type { CapabilitySearchQuery, CapabilitySearchResult } from '@skylineslink/contracts';
import type { Capability } from './catalog.ts';

type Summary = CapabilitySearchResult['tools'][number];

export function* matchTools(catalogue: Iterable<Capability>, match?: string, effect?: Capability['effect']): Generator<Summary> {
  const text = match?.trim().toLowerCase();
  for (const { id, toolName, schemaRevision, effect: kind, description } of catalogue) {
    if (effect && kind !== effect) continue;
    if (text && !id.toLowerCase().includes(text) && !toolName.toLowerCase().includes(text)
      && !description.toLowerCase().includes(text)) continue;
    yield { name: toolName, id, revision: schemaRevision, effect: kind, description };
  }
}

export function searchTools(catalogue: Iterable<Capability>, query: CapabilitySearchQuery): CapabilitySearchResult {
  const tools: Summary[] = [];
  const offset = query.offset ?? 0;
  let index = 0;
  for (const tool of matchTools(catalogue, query.match, query.effect)) {
    if (index++ < offset) continue;
    if (tools.length === 12) return { tools, nextOffset: offset + tools.length };
    tools.push(tool);
  }
  return { tools, nextOffset: null };
}
