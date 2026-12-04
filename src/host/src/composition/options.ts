import { parseArgs } from 'node:util';
import { isAbsolute } from 'node:path';
import { canonicalEnvironment, isDeploymentIdentifier } from '../shared/identifiers.ts';
export { canonicalEnvironment, isDeploymentIdentifier } from '../shared/identifiers.ts';

export function parseHostOptions(args: string[]) {
  const separator = args.indexOf('--');
  const ordinaryArgs = separator < 0 ? args : args.slice(0, separator);
  const { values, tokens } = parseArgs({ args: ordinaryArgs, tokens: true, options: { transport: { type: 'string', default: 'stdio' }, profile: { type: 'string' },
    environment: { type: 'string' }, 'core-manifest-sha256': { type: 'string' }, 'stdio-relay': { type: 'string' }, 'http-port': { type: 'string' },
    'history-reader': { type: 'string' } }, strict: true });
  const names = new Set<string>();
  for (const token of tokens) if (token.kind === 'option') {
    if (names.has(token.name)) throw new Error('连接参数重复。');
    names.add(token.name);
  }
  if (!values.profile || !values.environment || !isDeploymentIdentifier(values.profile)
    || !values['core-manifest-sha256'] || !/^[0-9a-f]{64}$/.test(values['core-manifest-sha256'])) throw new Error('连接参数无效。');
  const historyReader = values['history-reader'];
  if (historyReader !== undefined && (!isAbsolute(historyReader) || historyReader.length > 1024 || historyReader.includes('\0'))) throw new Error('历史读取依赖无效。');
  const identity = { profile: values.profile, environment: canonicalEnvironment(values.environment), coreManifestSha256: values['core-manifest-sha256'],
    ...(historyReader !== undefined ? { historyReader } : {}) };
  const relay = values['stdio-relay'];
  const port = values['http-port'];
  if (values.transport === 'cli' && relay === undefined && port === undefined && separator >= 0)
    return { ...identity, transport: 'cli' as const, command: args.slice(separator + 1) };
  if (separator >= 0) throw new Error('连接参数无效。');
  if (values.transport === 'stdio' && port === undefined && relay && /^[0-9a-f]{32}$/.test(relay))
    return { ...identity, transport: 'stdio' as const, stdioRelay: relay };
  if (values.transport === 'http' && relay === undefined && historyReader && port && /^\d{1,5}$/.test(port) && Number(port) >= 1 && Number(port) <= 65535)
    return { ...identity, transport: 'http' as const, port: Number(port), historyReader };
  throw new Error('连接参数无效。');
}
