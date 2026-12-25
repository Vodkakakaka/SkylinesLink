import { lstat, open, realpath } from 'node:fs/promises';
import { watch, type BigIntStats } from 'node:fs';
import { dirname, isAbsolute, join, parse, resolve } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { parseContractJson, requireContract, validateContract, schemaIds, type EnvironmentDiscovery, type AuthorizationSnapshotV2 } from '@skylineslink/contracts';
import { productVersion, internalContractVersion } from '../shared/identity.ts';
import { GameClientError } from './game-client.ts';
import { isLowerHex256 } from './auth-proof.ts';
import type { PipeConnection } from './named-pipe-client.ts';
import { canonicalEnvironment, isDeploymentIdentifier } from '../shared/identifiers.ts';

const authorizationFile = 'authorization.json';

export interface DiscoverySelection {
  environment: string;
  profile: string;
  coreManifestSha256: string;
  /** Internal composition/test dependency, never loaded from discovery JSON or a credential path. */
  userProfile: string;
}

type Observation = { path: string; stat: BigIntStats };
const sameIdentity = (a: BigIntStats, b: BigIntStats) => a.dev === b.dev && a.ino === b.ino;
const unsafe = () => new GameClientError('UNSAFE_CONNECTION_STORE', '连接存储路径或读取身份不安全。');
const changed = () => new GameClientError('STALE_DISCOVERY', '连接记录在读取期间发生变化，请重新建立客户端会话。');

async function observePath(path: string): Promise<Observation[]> {
  const parts: Observation[] = [];
  for (let item = path; ; item = dirname(item)) {
    if (parts.length >= 64) throw unsafe();
    const stat = await lstat(item, { bigint: true });
    if (stat.isSymbolicLink() || (parts.length === 0 ? !stat.isFile() : !stat.isDirectory())) throw unsafe();
    parts.push({ path: item, stat });
    if (dirname(item) === item) break;
  }
  const actual = await realpath(path);
  if (resolve(actual).toLowerCase() !== resolve(path).toLowerCase()) throw unsafe();
  return parts;
}

/** Supplementary Node checks, not a Windows ACL or race-free reparse-point proof. */
export async function readConnectionDocument(path: string, maximumBytes: number): Promise<unknown> {
  if (!Number.isSafeInteger(maximumBytes) || maximumBytes < 1 || maximumBytes > 65536) throw unsafe();
  const before = await observePath(path);
  const original = before[0]!.stat;
  if (original.size < 2n || original.size > BigInt(maximumBytes)) throw unsafe();
  const handle = await open(path, 'r');
  let bytes: Buffer | undefined;
  try {
    const opened = await handle.stat({ bigint: true });
    if (!opened.isFile() || !sameIdentity(original, opened) || opened.size !== original.size || opened.mtimeNs !== original.mtimeNs) throw changed();
    bytes = Buffer.alloc(Number(opened.size) + 1);
    let offset = 0;
    while (offset < bytes.length) {
      const read = await handle.read(bytes, offset, bytes.length - offset, offset);
      if (read.bytesRead === 0) break;
      offset += read.bytesRead;
    }
    const afterRead = await handle.stat({ bigint: true });
    const after = await observePath(path);
    if (offset !== Number(opened.size) || afterRead.size !== opened.size || afterRead.mtimeNs !== opened.mtimeNs
      || after[0]!.stat.size !== opened.size || after[0]!.stat.mtimeNs !== opened.mtimeNs
      || before.length !== after.length || before.some((entry, index) => !sameIdentity(entry.stat, after[index]!.stat))) throw changed();
    return parseContractJson(new TextDecoder('utf-8', { fatal: true }).decode(bytes.subarray(0, offset)));
  } finally { bytes?.fill(0); await handle.close(); }
}

function connectionDirectory(selection: DiscoverySelection): string {
    if (canonicalEnvironment(selection.environment) !== selection.environment || !isDeploymentIdentifier(selection.profile)
      || !isLowerHex256(selection.coreManifestSha256)) throw unsafe();
    if (!isAbsolute(selection.userProfile) || !/^[A-Za-z]:[\\/]$/.test(parse(selection.userProfile).root)
      || selection.userProfile.length > 1024) throw unsafe();
    return join(selection.userProfile, '.skylineslink', 'environments', selection.environment, 'connection');
}

export async function readAuthorizationProfile(selection: DiscoverySelection) {
    const directory = connectionDirectory(selection);
    let stored: unknown;
    try { stored = await readConnectionDocument(join(directory, authorizationFile), 65536); }
    catch (error) { if (isMissing(error)) throw new GameClientError('CONNECTION_NOT_CONFIGURED', '尚未找到授权记录。先用固定 Launcher 的 --cli connection-status 检查环境。首次只读连接可在玩家授权后用 --cli authorize-local-read 建立。'); throw error; }
    if (!validateContract(schemaIds.AuthorizationSnapshotV2, stored).valid)
      throw new GameClientError('CONNECTION_STORE_UNAVAILABLE', '授权记录无法按当前连接契约读取。');
    const snapshot = stored as AuthorizationSnapshotV2;
    if (snapshot.environmentId !== selection.environment || snapshot.authorityEpoch > snapshot.recordRevision ||
      snapshot.authorityEpoch === 0 && (snapshot.recordRevision !== 1 || snapshot.profiles.length !== 0)) throw unsafe();
    const ids = new Set<string>(), instances = new Set<string>();
    for (const profile of snapshot.profiles) {
      if (!isDeploymentIdentifier(profile.profileId) || ids.has(profile.profileId) || !/^[a-f0-9]{32}$/.test(profile.profileInstanceId)
        || instances.has(profile.profileInstanceId) || profile.grantEpoch > snapshot.recordRevision || !isLowerHex256(profile.internalToken)
        || (profile.externalHttpToken !== null && (!isLowerHex256(profile.externalHttpToken) || profile.externalHttpToken === profile.internalToken))) throw unsafe();
      ids.add(profile.profileId); instances.add(profile.profileInstanceId);
    }
    const profile = snapshot.profiles.find(candidate => candidate.profileId === selection.profile);
    if (!profile) throw new GameClientError('CONNECTION_NOT_CONFIGURED', '已有连接资料中没有所选档案。请核对 --profile 和 --environment。');
    if (profile.scopeMask === 0) throw new GameClientError('UNAUTHORIZED', '此连接授权已撤销。');
    return { snapshot, profile };
}

async function readPublishedConnection(selection: DiscoverySelection) {
  try {
    const directory = connectionDirectory(selection);
    let descriptor: unknown;
    try { descriptor = await readConnectionDocument(join(directory, 'discovery.json'), 4096); }
    catch (error) { if (isMissing(error)) throw new GameClientError('GAME_UNAVAILABLE', '当前未发现可用的游戏实例。用固定 Launcher 的 --cli connection-status 检查所选连接的已存权限。'); throw error; }
    requireContract(schemaIds.EnvironmentDiscovery, descriptor);
    const discovery = descriptor as EnvironmentDiscovery;
    if (discovery.environmentId !== selection.environment || !isLowerHex256(discovery.coreManifestSha256)) throw unsafe();
    if (discovery.productVersion !== productVersion || discovery.contractVersion !== internalContractVersion
      || discovery.coreManifestSha256 !== selection.coreManifestSha256) throw new GameClientError('INCOMPATIBLE_COMPONENT', '游戏与当前 Host 的发行不匹配，请使用同一核心发行。');
    const { snapshot, profile } = await readAuthorizationProfile(selection);
    if (snapshot.environmentId !== selection.environment || snapshot.authorityEpoch !== discovery.authorityEpoch) throw changed();
    const connection: PipeConnection = { pipeName: discovery.pipeName, profileId: profile.profileId, profileInstanceId: profile.profileInstanceId, token: profile.internalToken,
      instanceId: discovery.instanceId, environmentId: discovery.environmentId, authorityEpoch: discovery.authorityEpoch,
      processId: discovery.processId,
      grantEpoch: profile.grantEpoch, coreManifestSha256: selection.coreManifestSha256, productVersion, contractVersion: internalContractVersion };
    return { connection, profile };
  } catch (error) {
    if (error instanceof GameClientError) throw error;
    throw new GameClientError('CONNECTION_STORE_UNAVAILABLE', '连接记录无法安全读取或未满足当前契约。');
  }
}

export async function discoverConnection(selection: DiscoverySelection): Promise<PipeConnection> {
  return (await readPublishedConnection(selection)).connection;
}

export async function discoverHttpConnection(selection: DiscoverySelection) {
  let connection: PipeConnection | undefined;
  let profile: AuthorizationSnapshotV2['profiles'][number];
  let authorityEpoch: number;
  try {
    const published = await readPublishedConnection(selection);
    ({ connection, profile } = published);
    authorityEpoch = connection.authorityEpoch;
  } catch (error) {
    if (!(error instanceof GameClientError) || error.code !== 'GAME_UNAVAILABLE') throw error;
    const selected = await readAuthorizationProfile(selection);
    profile = selected.profile;
    authorityEpoch = selected.snapshot.authorityEpoch;
  }
  const scopes: string[] = [];
  if ((profile.scopeMask & 1) !== 0) scopes.push('read');
  if ((profile.scopeMask & 4) !== 0) scopes.push('control');
  if (!profile.externalHttpToken || scopes.length === 0)
    throw new GameClientError('HTTP_NOT_CONFIGURED', '当前连接未启用本机 HTTP。');
  return {
    connection,
    handoff: { environmentId: selection.environment, profileId: profile.profileId, profileInstanceId: profile.profileInstanceId,
      grantEpoch: profile.grantEpoch, authorityEpoch, coreManifestSha256: selection.coreManifestSha256 },
    authorization: { token: profile.externalHttpToken, profileId: profile.profileId, scopes },
  };
}

/** Watch one private directory because the authority replaces the authorization file atomically. */
export async function watchHttpAuthorization(selection: DiscoverySelection,
  { profileInstanceId, grantEpoch }: Pick<PipeConnection, 'profileInstanceId' | 'grantEpoch'>, token: string) {
  const invalidated = new AbortController();
  let pending: Promise<void> | undefined;
  let dirty = false;
  let closed = false;
  const watcher = watch(connectionDirectory(selection), { persistent: false }, (_event, name) => {
    if (name === null || name.toLowerCase() === authorizationFile) check();
  });
  const stopped = new Promise<void>(resolve => watcher.once('close', resolve));
  const invalidate = () => {
    invalidated.abort(new GameClientError('HTTP_AUTHORIZATION_CHANGED', '本机 HTTP 授权已变更或不可读取。'));
    watcher.close();
  };
  watcher.on('error', invalidate);

  async function readCurrent() {
    try { return await readAuthorizationProfile(selection); }
    catch (error) {
      if (!(error instanceof GameClientError) || error.code !== 'STALE_DISCOVERY' && error.code !== 'CONNECTION_NOT_CONFIGURED') throw error;
      // Windows emits the replacement event before the new name is readable.
      await delay(25);
      return readAuthorizationProfile(selection);
    }
  }
  function check() {
    if (closed || invalidated.signal.aborted) return;
    dirty = true;
    pending ??= (async () => {
      while (dirty && !closed && !invalidated.signal.aborted) {
        dirty = false;
        try {
          const { profile } = await readCurrent();
          // A new game epoch does not change this HTTP grant or extend the old drain.
          if (!closed && (profile.profileInstanceId !== profileInstanceId || profile.grantEpoch !== grantEpoch
            || profile.externalHttpToken !== token)) invalidate();
        } catch { if (!closed) invalidate(); }
      }
    })().finally(() => { pending = undefined; });
  }
  async function close() {
    closed = true;
    watcher.close();
    await Promise.all([stopped, pending]);
  }
  check();
  await pending;
  if (invalidated.signal.aborted) {
    await close();
    invalidated.signal.throwIfAborted();
  }
  return { signal: invalidated.signal, close };
}

function isMissing(error: unknown): boolean { return error instanceof Error && 'code' in error && error.code === 'ENOENT'; }
