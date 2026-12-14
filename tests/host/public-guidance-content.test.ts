import { test } from 'node:test';
import assert from 'node:assert/strict';
import { capabilities, requireContract, schemaIds } from '../../contracts/ts/index.ts';
import { guideTranslations } from '../../src/host/src/guidance/content.ts';
import { productVersion } from '../../src/host/src/shared/product-version.generated.ts';

const scalarLength = (value: string) => [...value].length;
const bounded = (value: string, maximum: number) => {
  assert.equal(typeof value, 'string');
  assert.ok(scalarLength(value) >= 1 && scalarLength(value) <= maximum);
};

test('公共指引六主题成对中英文，稳定ID/修订/能力引用一致', () => {
  assert.equal(guideTranslations.length, 12);
  const groups = new Map<string, (typeof guideTranslations)[number][]>();
  for (const guide of guideTranslations) {
    const group = groups.get(guide.guideId) ?? [];
    assert.equal(group.some(item => item.language === guide.language), false);
    group.push(guide); groups.set(guide.guideId, group);
  }
  assert.deepEqual([...groups.keys()].sort(), ['building-inspection', 'getting-started', 'module-runtime', 'operation-status', 'planning', 'transport-observation']);
  for (const group of groups.values()) {
    assert.deepEqual(group.map(item => item.language).sort(), ['en', 'zh-CN']);
    const english = group.find(item => item.language === 'en')!;
    const chinese = group.find(item => item.language === 'zh-CN')!;
    assert.equal(english.revision, chinese.revision);
    assert.deepEqual(english.capabilityRefs, chinese.capabilityRefs);
    assert.notEqual(english.title, chinese.title);
    assert.notEqual(english.bodyMarkdown, chinese.bodyMarkdown);
    assert.match(chinese.bodyMarkdown, /\p{Script=Han}/u);
  }
});

test('随包公共内容字段与标量长度有限，所有引用绑定当前生成能力修订', () => {
  const approved = new Set([
    'system.context', 'operations.get', 'saves.create', 'saves.list', 'saves.autosave.get', 'saves.reopen', 'guidance.search',
    'saves.local.fingerprint',
    'saves.continue.get',
    'saves.continue',
    'system.resources.get',
    'game.maps.list',
    'game.new',
    'game.launch',
    'game.launch.get',
    'game.launch.release',
    'game.launch.presentation.get',
    'game.exit',
    'saves.overwrite',
    'saves.overwrite.recover',
    'simulation.speed.set',
    'simulation.advance',
    'simulation.advance.cancel',
    'simulation.progress.get',
    'milestones.get', 'milestones.close',
    'progression.get', 'progression.land.get', 'progression.land.purchase',
    'progression.development.list', 'progression.development.unlock',
    'guidance.get', 'capabilities.search', 'capabilities.describe', 'tasks.list', 'tasks.stop', 'tasks.stop.get',
    'tasks.context.issue', 'tasks.create', 'tasks.create.get', 'tasks.goal.get',
    'tasks.goal.revise', 'tasks.goal.revise.get',
    'tasks.resume.get',
    'system.modules.get',
    'city.overview',
    'buildings.inspect',
    'workplaces.get',
    'assets.placement.list',
    'network.asset.get',
    'network.road.definition.get',
    'network.road.build',
    'network.edge.get',
    'network.road.zoning.preflight',
    'network.road.zoning.set',
    'zoning.types.list', 'zoning.cells.get', 'zoning.lots.get',
    'zoning.paint.preflight', 'zoning.paint',
    'buildings.placement.definition.get',
    'buildings.upgrades.definition.get',
    'buildings.upgrades.install',
    'buildings.build',
    'saves.autosave.set',
    'transport.outside.list', 'network.node.get', 'transport.stops.list', 'transport.stop.lines.get',
    'transport.line.segments.get', 'transport.segment.path.get', 'economy.parking.get', 'city.policies.get',
  ]);
  for (const guide of guideTranslations) {
    requireContract(schemaIds.GuidanceDocument, { sourceKind: 'productGuide', productVersion, ...guide });
    assert.deepEqual(Object.keys(guide).sort(), ['guideId', 'revision', 'language', 'title', 'summary', 'bodyMarkdown', 'capabilityRefs'].sort());
    bounded(guide.guideId, 64); bounded(guide.revision, 32); bounded(guide.title, 128);
    bounded(guide.summary, 512); bounded(guide.bodyMarkdown, 12000);
    assert.ok(['en', 'zh-CN'].includes(guide.language));
    assert.ok(guide.capabilityRefs.length <= 16);
    assert.equal(new Set(guide.capabilityRefs.map(item => item.capabilityId)).size, guide.capabilityRefs.length);
    for (const reference of guide.capabilityRefs) {
      assert.deepEqual(Object.keys(reference).sort(), ['capabilityId', 'schemaRevision']);
      assert.ok(approved.has(reference.capabilityId));
      const current = capabilities.find(item => item.id === reference.capabilityId);
      assert.ok(current, `Missing active capability: ${reference.capabilityId}`);
      assert.equal(current.schemaRevision, reference.schemaRevision);
    }
  }
});

test('施工指引的中英文都能找到同一批预检、提交和回查工具', () => {
  const steps = [
    'network.road.definition.get', 'network.road.build', 'network.edge.get',
    'network.road.zoning.preflight', 'network.road.zoning.set',
    'zoning.paint.preflight', 'zoning.paint', 'zoning.cells.get',
    'buildings.placement.definition.get', 'buildings.build', 'buildings.inspect', 'buildings.upgrades.definition.get', 'buildings.upgrades.install',
    'tasks.context.issue', 'operations.get',
  ];
  for (const guide of guideTranslations.filter(guide => guide.guideId === 'building-inspection')) {
    for (const id of steps) {
      assert.ok(guide.capabilityRefs.some(ref => ref.capabilityId === id), `${guide.language}: ${id}`);
      const tool = capabilities.find(capability => capability.id === id)!.toolName;
      assert.ok(guide.bodyMarkdown.includes(tool), `${guide.language}: ${tool}`);
    }
  }
});

test('公共内容和所有嵌套引用不可由一次读取修改后影响其他客户端', () => {
  assert.ok(Object.isFrozen(guideTranslations));
  for (const guide of guideTranslations) {
    assert.ok(Object.isFrozen(guide));
    assert.ok(Object.isFrozen(guide.capabilityRefs));
    assert.ok(guide.capabilityRefs.every(reference => Object.isFrozen(reference)));
  }
  const first = guideTranslations[0];
  const original = first.title;
  assert.equal(Reflect.set(first, 'title', 'changed by one caller'), false);
  assert.equal(first.title, original);
});
