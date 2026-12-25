import { requireContract, schemaIds, type ModuleRuntimeQuery } from '@skylineslink/contracts';
import type { Capability } from '../catalog/catalog.ts';
import { GameClientError, type GameClient } from './game-client.ts';
import { type ReadScope, validReadScope } from './read-scope.ts';
import { requireTaskResume } from './task-resume-result.ts';
import { requireLandState } from './land-result.ts';
import { requireContinueGame, requireGameContext, requireMenuPage, requireReferenceSave, requireSaveFingerprint } from './menu-result.ts';
import { requireLots, requireLotAssets, requireLotBuildings } from './zoning-result.ts';
import { copyModuleRuntimeQuery, requireModuleRuntimePage } from './module-runtime-result.ts';
import { requireCityOverview } from './city-overview-result.ts';
import { requireSimulationProgress } from './simulation-progress-result.ts';
import { requireMilestoneState } from './milestone-state-result.ts';
import { requireProgression } from './progression-result.ts';
import { copyDevelopmentNodeQuery, requireDevelopmentNodePage } from './development-node-result.ts';
import { copyBuildingInspectionQuery, requireBuildingInspection } from './building-inspection-result.ts';
import { readObjectNameQuery, requireObjectNameResult } from './object-name-result.ts';
import { copyPlacementAssetsQuery, requirePlacementAssetsPage } from './placement-assets-result.ts';
import { readBuildingPlacementQuery, requireBuildingPlacementPreflight } from './building-placement-result.ts';
import { readBuildingDefinitionQuery, requireBuildingDefinitionResult,
  readBuildingRelocationQuery, requireBuildingRelocationResult, readBuildingUpgradeQuery, requireBuildingUpgradeDefinition } from './building-definition-result.ts';
import { readRoadDefinitionQuery, requireRoadDefinitionResult } from './road-definition-result.ts';
import { entityReadBinding, readEntityQuery, requireEntityReadResult } from './entity-read-result.ts';

type Read = (game: Pick<GameClient, 'call' | 'instanceId'>, args: unknown, signal: AbortSignal) => Promise<unknown>;

/** Discovery can outlive the caller's view of the arguments. Neither the caller
 * nor the transport owns the selector used to verify the response. */
export function bindGameRead({ id, schemaRevision, inputId, validateOutput }: Capability): Read | undefined {
  function query<Q>(capture: (value: unknown) => Q,
    check: (query: Q, value: unknown, instanceId?: string) => unknown): Read {
    return async (game, args, signal) => {
      const selector = capture(args);
      const value = await game.call(id, schemaRevision, structuredClone(selector), signal);
      return check(selector, value, game.instanceId);
    };
  }
  function current(check: (value: unknown, instanceId?: string) => unknown): Read {
    return async (game, args, signal) => {
      requireContract(inputId, args);
      const value = await game.call(id, schemaRevision, {}, signal);
      return check(value, game.instanceId);
    };
  }

  function checked<Q, R>(check?: (request: Q, reply: R, instanceId?: string) => void): Read {
    return query(args => {
      requireContract(inputId, args);
      const selector = structuredClone(args) as Q & { scope?: ReadScope };
      if (selector.scope && !validReadScope(selector.scope))
        throw new GameClientError('INVALID_ARGUMENT', '查询需要有效加载代次。');
      return selector;
    }, (selector, reply, instanceId) => {
      if (!validateOutput(reply).valid)
        throw new GameClientError('INVALID_GAME_RESULT', '游戏返回结果未满足契约。');
      const { scope } = reply as { scope?: ReadScope };
      if (scope && !validReadScope(scope, instanceId, selector.scope))
        throw new GameClientError('INVALID_GAME_RESULT', '查询回包与已认证的游戏实例或请求的加载代次不符。');
      check?.(selector, reply as R, instanceId);
      return reply;
    });
  }

  const entity = entityReadBinding(id, schemaRevision);
  if (entity) return query(args => readEntityQuery(entity, args),
    (selector, value, instanceId) => requireEntityReadResult(entity, selector, value, instanceId));

  switch (`${id}@${schemaRevision}`) {
    case 'system.context@6': return checked(requireGameContext);
    case 'game.maps.list@4':
    case 'saves.list@4': return checked(requireMenuPage);
    case 'saves.reference.get@1': return checked(requireReferenceSave);
    case 'saves.local.fingerprint@1': return checked(requireSaveFingerprint);
    case 'saves.continue.get@6': return checked(requireContinueGame);
    case 'progression.land.get@2': return checked(requireLandState);
    case 'zoning.lots.get@1': return checked(requireLots);
    case 'zoning.lot.assets.list@1': return checked(requireLotAssets);
    case 'zoning.lot.buildings.get@1': return checked(requireLotBuildings);
    case 'tasks.resume.get@6': return checked(requireTaskResume);
    case 'saves.autosave.get@1':
    case 'city.demand.get@1': return checked();
    case 'city.overview@2': return current(requireCityOverview);
    case 'simulation.progress.get@3': return current(requireSimulationProgress);
    case 'milestones.get@1': return current(requireMilestoneState);
    case 'progression.get@2': return current(requireProgression);
    case 'progression.development.list@1': return query(copyDevelopmentNodeQuery, requireDevelopmentNodePage);
    case 'buildings.inspect@2': return query(copyBuildingInspectionQuery, requireBuildingInspection);
    case 'buildings.placement.definition.get@5': return query(readBuildingDefinitionQuery, requireBuildingDefinitionResult);
    case 'buildings.relocation.definition.get@2': return query(readBuildingRelocationQuery, requireBuildingRelocationResult);
    case 'buildings.upgrades.definition.get@13': return query(readBuildingUpgradeQuery, requireBuildingUpgradeDefinition);
    case 'network.road.definition.get@17': return query(readRoadDefinitionQuery, requireRoadDefinitionResult);
    case 'buildings.placement.preflight@2': return query(readBuildingPlacementQuery, requireBuildingPlacementPreflight);
    case 'assets.placement.list@4': return query(copyPlacementAssetsQuery, requirePlacementAssetsPage);
    case 'objects.name.get@2': return query(readObjectNameQuery, requireObjectNameResult);
    case 'system.modules.get@1': return query(value => {
      requireContract(schemaIds.ModuleRuntimeQuery, value);
      return copyModuleRuntimeQuery(value as ModuleRuntimeQuery);
    }, requireModuleRuntimePage);
  }
}
