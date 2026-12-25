import type { ZoneLotsQuery, ZoneLotsResult, ZoneLotAssetsQuery, ZoneLotAssetsResult,
  ZoneLotBuildingsQuery, ZoneLotBuildingsResult } from '@skylineslink/contracts';
import { isLowerHex256 } from './auth-proof.ts';
import { GameClientError } from './game-client.ts';

function sameLot({ block, lot }: ZoneLotAssetsQuery | ZoneLotBuildingsQuery,
  reply: Extract<ZoneLotAssetsResult | ZoneLotBuildingsResult, { kind: 'page' | 'site' }>): boolean {
  return reply.block.index === block.index && reply.block.version === block.version &&
    reply.lot.column === lot.column && reply.lot.row === lot.row && reply.lot.zoneType === lot.zoneType &&
    reply.lot.widthCells === lot.widthCells && reply.lot.depthCells === lot.depthCells;
}

export function requireLots(query: ZoneLotsQuery, reply: ZoneLotsResult): void {
  if (reply.kind !== 'lots') return;
  if (reply.blocks.length !== query.blocks.length ||
      reply.blocks.some(({ block }, index) => block.index !== query.blocks[index]!.index || block.version !== query.blocks[index]!.version) ||
      reply.blocks.reduce((count, { observation }) => count + (observation.kind === 'observed' ? observation.lots.length : 0), 0) > 64)
    throw new GameClientError('INVALID_GAME_RESULT', '空置地块回包与格块或读取额度不符。');
}

export function requireLotAssets(query: ZoneLotAssetsQuery, page: ZoneLotAssetsResult): void {
  if (page.kind !== 'page') return;
  const offset = query.page?.offset ?? 0;
  const end = offset + page.assets.length;
  if (!sameLot(query, page) || page.offset !== offset || offset > 0 && page.total <= offset ||
      page.assets.length !== Math.min(16, page.total - offset) || !isLowerHex256(page.version) ||
      query.page && query.page.version !== page.version ||
      (end < page.total ? page.next?.offset !== end || page.next.version !== page.version : page.next !== null) ||
      page.assets.some((asset, index) => asset.prefab.index <= (page.assets[index - 1]?.prefab.index ?? 0) ||
        asset.widthCells > query.lot.widthCells || asset.depthCells > query.lot.depthCells || asset.heightMeters > page.heightAllowanceMeters))
    throw new GameClientError('INVALID_GAME_RESULT', '可生长资产回包与本次地块、尺寸或分页不符。');
}

export function requireLotBuildings(query: ZoneLotBuildingsQuery, site: ZoneLotBuildingsResult): void {
  if (site.kind !== 'site') return;
  if (!sameLot(query, site) || site.corners.length !== query.corners.length ||
      site.corners.some((point, i) => point.x !== query.corners[i]!.x || point.z !== query.corners[i]!.z) ||
      site.buildings.some(({ entity }, i) => entity.index <= (site.buildings[i - 1]?.entity.index ?? 0)))
    throw new GameClientError('INVALID_GAME_RESULT', '地块建筑回包与本次位置或建筑引用不符。');
}
