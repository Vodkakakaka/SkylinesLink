import { capabilities } from '@skylineslink/contracts';

export type Capability = (typeof capabilities)[number];

export const productCapabilities: readonly Capability[] = capabilities;
const byId = new Map(productCapabilities.map(item => [item.id, item]));

export function productCapability(id: string, revision?: string): Capability | undefined {
  const item = byId.get(id);
  return revision === undefined || item?.schemaRevision === revision ? item : undefined;
}
