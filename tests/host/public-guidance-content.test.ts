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

test('公共指引各主题成对提供中英文，稳定 ID、修订和能力引用一致', () => {
  const groups = new Map<string, (typeof guideTranslations)[number][]>();
  for (const guide of guideTranslations) {
    const group = groups.get(guide.guideId) ?? [];
    assert.equal(group.some(item => item.language === guide.language), false);
    group.push(guide); groups.set(guide.guideId, group);
  }
  assert.deepEqual([...groups.keys()].sort(), ['building-inspection', 'city-progression', 'getting-started', 'module-runtime', 'operation-status', 'planning', 'transport-observation', 'water-supply']);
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
  const byId = new Map(capabilities.map(item => [item.id, item]));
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
      const current = byId.get(reference.capabilityId);
      assert.ok(current, `Missing active capability: ${reference.capabilityId}`);
      assert.equal(current.schemaRevision, reference.schemaRevision);
      if (guide.guideId === 'city-progression' || guide.guideId === 'getting-started')
        assert.ok(guide.bodyMarkdown.includes(current.toolName), current.toolName);
      if (guide.guideId === 'transport-observation' || guide.guideId === 'water-supply') {
        assert.equal(current.effect, 'read');
        assert.ok(guide.bodyMarkdown.includes(current.id), current.id);
      }
    }
  }
});

test('公交排查指引可用 Read 权限从线路定位到载客与候车，配置查询按需取配车数', () => {
  for (const guide of guideTranslations.filter(guide => guide.guideId === 'transport-observation')) {
    assert.match(guide.bodyMarkdown, /waitingPassengers/);
    assert.match(guide.bodyMarkdown, /includeAllocation/);
    assert.match(guide.bodyMarkdown, /"load"/);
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
