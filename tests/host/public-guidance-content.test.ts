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

test('公共指引五主题成对中英文，稳定ID/修订/能力引用一致', () => {
  assert.equal(guideTranslations.length, 10);
  const groups = new Map<string, (typeof guideTranslations)[number][]>();
  for (const guide of guideTranslations) {
    const group = groups.get(guide.guideId) ?? [];
    assert.equal(group.some(item => item.language === guide.language), false);
    group.push(guide); groups.set(guide.guideId, group);
  }
  assert.deepEqual([...groups.keys()].sort(), ['building-inspection', 'getting-started', 'module-runtime', 'operation-status', 'planning']);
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
  const approved = new Map([
    ['system.context', '6'], ['operations.get', '36'], ['saves.create', '3'], ['saves.list', '4'], ['saves.autosave.get', '1'], ['saves.reopen', '5'], ['guidance.search', '1'],
    ['saves.local.fingerprint', '1'],
    ['saves.continue.get', '6'],
    ['saves.continue', '1'],
    ['system.resources.get', '1'],
    ['game.maps.list', '4'],
    ['game.new', '1'],
    ['game.launch', '1'],
    ['game.launch.get', '3'],
    ['game.launch.release', '1'],
    ['game.launch.presentation.get', '2'],
    ['game.exit', '1'],
    ['saves.overwrite', '2'],
    ['saves.overwrite.recover', '1'],
    ['simulation.speed.set', '1'],
    ['simulation.advance', '1'],
    ['simulation.advance.cancel', '1'],
    ['simulation.progress.get', '3'],
    ['milestones.get', '1'], ['milestones.close', '1'],
    ['progression.get', '2'], ['progression.land.get', '2'], ['progression.land.purchase', '1'],
    ['progression.development.list', '1'], ['progression.development.unlock', '1'],
    ['guidance.get', '1'], ['capabilities.describe', '1'], ['tasks.list', '2'], ['tasks.stop', '1'], ['tasks.stop.get', '1'],
    ['tasks.context.issue', '1'], ['tasks.create', '1'], ['tasks.create.get', '2'], ['tasks.goal.get', '1'],
    ['tasks.goal.revise', '1'], ['tasks.goal.revise.get', '1'],
    ['tasks.resume.get', '6'],
    ['system.modules.get', '1'],
    ['city.overview', '2'],
    ['buildings.inspect', '2'],
    ['workplaces.get', '1'],
    ['assets.placement.list', '2'],
    ['network.asset.get', '1'],
    ['network.road.definition.get', '17'],
    ['network.road.build', '1'],
    ['network.edge.get', '4'],
    ['network.road.zoning.preflight', '4'],
    ['network.road.zoning.set', '2'],
    ['zoning.types.list', '1'], ['zoning.cells.get', '1'], ['zoning.lots.get', '1'],
    ['zoning.paint.preflight', '2'], ['zoning.paint', '1'],
    ['buildings.placement.definition.get', '5'],
    ['buildings.upgrades.definition.get', '13'],
    ['buildings.upgrades.install', '2'],
    ['buildings.build', '1'],
    ['saves.autosave.set', '1'],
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
      assert.equal(approved.get(reference.capabilityId), reference.schemaRevision);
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
