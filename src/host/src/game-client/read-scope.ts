export type ReadScope = { instanceId: string; generation: string; gameState?: 'menu' | 'ready' };

export function validGeneration(value: string, allowZero = false): boolean {
  return typeof value === 'string' && (allowZero && value === '0' ||
    /^[1-9][0-9]{0,18}$/.test(value) && (value.length < 19 || value <= '9223372036854775807'));
}

export function validReadScope({ instanceId, generation, gameState }: ReadScope, authenticated?: string, requested?: ReadScope): boolean {
  return typeof instanceId === 'string' && validGeneration(generation, gameState === 'menu')
    && (authenticated === undefined || instanceId === authenticated)
    && (requested === undefined || instanceId === requested.instanceId && generation === requested.generation);
}
