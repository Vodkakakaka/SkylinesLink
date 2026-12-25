import type { ContextV6, ContinueGameResultV6, LocalSaveFingerprintQuery, LocalSaveFingerprintResult,
  NewGameMapListQuery, NewGameMapListResult, ReferenceSaveQuery, ReferenceSaveResult, SaveListQuery, SaveListResultV4 } from '@skylineslink/contracts';
import { isLowerHex256 } from './auth-proof.ts';
import { GameClientError } from './game-client.ts';
import { validGeneration } from './read-scope.ts';

export function requireGameContext(_query: unknown, context: ContextV6): void {
  const { gameState, menuGeneration, world } = context;
  if (context.contractVersion !== '6' || (gameState === 'ready') !== (world !== null) ||
      (gameState === 'menu' ? menuGeneration === null || !validGeneration(menuGeneration, true) : menuGeneration !== null))
    throw new GameClientError('INVALID_GAME_RESULT', '游戏状态与菜单或城市加载范围不符。');
  if (!world) return;

  const { generation, sourceSaveAssetId, sourceSaveProviderId, sourceSaveFingerprint } = world;
  if (!validGeneration(generation) || sourceSaveProviderId !== null && sourceSaveAssetId === null ||
      sourceSaveFingerprint !== null && (sourceSaveProviderId !== 'local' || !isLowerHex256(sourceSaveFingerprint.sha256)))
    throw new GameClientError('INVALID_GAME_RESULT', '当前城市的加载代次或原始存档证据无效。');
}

export function requireMenuPage(query: NewGameMapListQuery | SaveListQuery, page: NewGameMapListResult | SaveListResultV4): void {
  if (page.kind !== 'page') return;
  const includeOptions = 'includeOptions' in query && query.includeOptions === true;
  const limit = includeOptions ? Math.min(8, query.limit) : query.limit;
  const options = 'options' in page ? page.options : undefined;
  const { offset, scope, listVersion, nextCursor, entries } = page;
  // Native lists may skip slots without a usable asset or stop early at the byte limit.
  const scanned = nextCursor ? nextCursor.offset - offset : limit;
  const matchesPage = (cursor: NonNullable<SaveListQuery['cursor']>) =>
    cursor.instanceId === scope.instanceId && cursor.generation === scope.generation && cursor.listVersion === listVersion;
  if (offset !== (query.cursor?.offset ?? 0) || scanned < 1 || scanned > limit || entries.length > scanned ||
      (options !== undefined) !== includeOptions || (options?.modeIds?.length ?? 0) > scanned ||
      (options?.themeIds?.length ?? 0) > scanned || query.cursor && !matchesPage(query.cursor) ||
      nextCursor && !matchesPage(nextCursor))
    throw new GameClientError('INVALID_GAME_RESULT', '菜单列表的返回内容与加载代次、列表版本或请求位置不符。');

  if ('filter' in page) return;
  for (const save of page.entries) {
    // A present but null reference version still identifies a read-only reference save.
    const { cloudStorage, cloudCandidateVersion: cloud, referenceCandidateVersion: reference } = save;
    if (cloud !== null && (cloudStorage === null || !isLowerHex256(cloud)) ||
        reference !== undefined && (cloudStorage !== null || !save.readOnly || reference !== null && !isLowerHex256(reference)))
      throw new GameClientError('INVALID_GAME_RESULT', '存档来源与只读状态或候选版本不符。');
  }
}

export function requireReferenceSave(query: ReferenceSaveQuery, result: ReferenceSaveResult): void {
  if (result.kind !== 'reference') return;
  const { offset, entries, contentCount, recordedModCount, nextOffset } = result;
  const total = contentCount + recordedModCount;
  const end = offset + entries.length;
  if (query.scope.gameState !== result.scope.gameState || query.metadataAssetId !== result.metadataAssetId ||
      query.candidateVersion !== result.candidateVersion || !isLowerHex256(result.candidateVersion) ||
      offset !== query.offset || end > total || (total > 0 && entries.length === 0) ||
      nextOffset !== (end === total ? null : end) || entries.some((entry, index) => {
        const content = offset + index < contentCount;
        if (content !== (entry.kind === 'content')) return true;
        return content
          ? entry.activeVersion !== null || entry.version !== null || entry.activeModId !== null ||
              !['available', 'unavailable', 'unknown'].includes(entry.status)
          : entry.status === 'available' || entry.status === 'unavailable' ||
            entry.status === 'exact' && (!entry.version || entry.version !== entry.activeVersion) ||
            entry.status === 'versionChanged' && (!entry.version || !entry.activeVersion || entry.version === entry.activeVersion);
      }))
    throw new GameClientError('INVALID_GAME_RESULT', '参考存档版本、依赖类别或返回范围与请求不符。');
}

export function requireSaveFingerprint(query: LocalSaveFingerprintQuery, read: LocalSaveFingerprintResult): void {
  if (read.kind === 'found' && (read.metadataAssetId !== query.metadataAssetId ||
      read.fingerprint.bytes > query.maximumBytes || !isLowerHex256(read.fingerprint.sha256)))
    throw new GameClientError('INVALID_GAME_RESULT', '存档指纹与所选资产或读取额度不符。');
}

export function requireContinueGame(_query: unknown, preview: ContinueGameResultV6): void {
  if (preview.kind !== 'savedGame') return;
  const { cloudStorage, storage, candidateVersion, versionUnavailableReason, readOnly } = preview.save;
  if (cloudStorage !== null && storage !== 'cloud')
    throw new GameClientError('INVALID_GAME_RESULT', '继续候选的存储来源与云存储名称不符。');
  if ((candidateVersion === null) !== (versionUnavailableReason !== null) ||
      readOnly !== (versionUnavailableReason === 'LAST_SAVE_READ_ONLY') ||
      candidateVersion !== null && !isLowerHex256(candidateVersion))
    throw new GameClientError('INVALID_GAME_RESULT', '继续候选的版本与原生资格不符。');
}
