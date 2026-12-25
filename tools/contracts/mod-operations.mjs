// Fixed operations only. A client never supplies a CLR type, method or raw invocation.
const object = properties => ({
  type: 'object', properties, required: Object.keys(properties), additionalProperties: false,
});
const branch = (kind, fields = {}) => object({ kind: { type: 'string', const: kind }, ...fields });
const nullable = schema => ({ anyOf: [schema, { type: 'null' }] });
const text = maxLength => ({ type: 'string', minLength: 1, maxLength });
const flag = { type: 'boolean' };
const integer = (minimum = 0, maximum = 2147483647) => ({ type: 'integer', minimum, maximum });
const number = (minimum, maximum) => ({ type: 'number', minimum, maximum });
const count = integer();
const label = nullable(text(128));
const quantity = number(-1e12, 1e12);
const point = object({ x: number(-32768, 32768), z: number(-32768, 32768) });
const page = nullable(object({ offset: integer(1), revision: count }));
const document = (register, source, name, fields, revision = 1) => register({
  name, schema: { $schema: source.$schema, $id: 'urn:skylineslink:contract:' + name + ':' + revision, ...fields },
});

export function registerModOperations(register, source, write) {
  const scope = source.$defs.Scope;
  const entity = source.$defs.EntityRef;
  function operations(stem, topics, results, actions, readRevision = 1, applyRevision = 1) {
    document(register, source, stem + '-query', object({ scope, topic: { oneOf: topics } }), readRevision);
    document(register, source, stem + '-result', { oneOf: [
      ...results, branch('unavailable', { reason: text(64) }),
    ] }, readRevision);
    document(register, source, stem + '-apply-query', object({
      scope, target: { oneOf: actions }, submissionKey: write.$defs.SubmissionKey,
    }), applyRevision);
  }
  const rowset = (kind, fields, extra = {}) => branch(kind, {
    scope, ...extra, offset: count, total: count, revision: count, next: page,
    entries: { type: 'array', maxItems: 6, items: object(fields) },
  });

  const ticket = { type: 'string', minLength: 32, maxLength: 32 };
  const design = { ticket, recipeId: text(128) };
  const control = { path: text(160), controlId: text(128) };
  const groupId = integer(1);

  const asset = { ref: entity, nativeId: text(512) };
  const expected = { expected: flag, desired: flag };
  const tag = text(80);
  operations('catalog', [
    branch('package', { modId: text(16), page }),
    branch('services'), branch('asset', asset), branch('language', { key: text(256) }),
    branch('tags', { ...asset, page }), branch('categories', { page }), branch('importers', { page }),
  ], [
    branch('services', {
      scope, locale: label, activeTool: label, selection: nullable(ticket),
      findIt: nullable(object({ ready: flag, count, categories: count, category: label, subCategory: label,
        sorting: label, descending: flag, strict: flag, linguistic: flag, hideRandom: flag, hideBrandsFromAny: flag })),
      translator: nullable(object({ initialized: flag, current: count, fallback: count, fallbackMods: count,
        overwrite: flag, restrict: flag, loadLanguagePacks: flag })),
      extraLib: nullable(object({ prefabService: flag, toolbar: flag, notifications: flag })),
      importer: nullable(object({ importing: flag, preImporters: count, importers: count, componentImporters: count,
        database: flag, databaseVersion: count, imported: nullable(count), finished: flag })),
      skyve: nullable(object({ installed: flag, current: flag })),
      unifiedIcons: nullable(flag), assetIconLibrary: nullable(flag),
      iconPack: nullable(object({ style: label, overwrite: flag, ready: flag, count: nullable(count) })),
    }),
    branch('asset', {
      scope, ...asset, name: label, sourceModId: nullable(text(16)), type: label, locked: flag,
      available: nullable(flag), canSelect: flag, selectionReason: nullable(text(64)),
      selected: flag, activeTool: label, selection: nullable(ticket), icon: nullable(text(512)),
      libraryIcon: nullable(object({ resource: nullable(text(512)), active: flag })),
      findIt: nullable(object({ name: label, category: label, subCategory: label, thumbnail: nullable(text(512)),
        fallbackThumbnail: nullable(text(512)), categoryThumbnail: nullable(text(512)), random: flag,
        favorite: flag, creatorTags: count, customTags: count, uiOrder: integer(-2147483648) })),
    }),
    branch('language', {
      scope, key: text(256), locale: label, active: nullable(text(768)), current: nullable(text(768)),
      fallback: nullable(text(768)), differs: flag,
    }),
    rowset('package', {
      source: { type: 'string', enum: ['paradox', 'skyve'] }, relation: text(48),
      modId: nullable(text(16)), name: label, active: nullable(flag), loaded: nullable(flag),
      action: label,
    }, {
      modId: text(16), packageRevision: nullable(text(32)), gameVersion: label,
      restartRequired: flag, managed: flag, loadError: flag,
      playset: nullable(object({ order: nullable(count), enabled: nullable(flag), matchesActive: flag,
        updatedUtc: text(40) })),
      metadata: nullable(object({ requiredGameVersion: label, updatedUtc: text(40) })),
      skyve: nullable(object({ updatedUtc: text(40), listed: flag, reviewDate: nullable(text(40)),
        gameVersion: label, stability: label, savegameEffect: label, reports: nullable(count) })),
      issues: { type: 'array', maxItems: 6, items: text(64) },
    }),
    rowset('categories', { category: text(128), subCategory: text(128), assets: count }),
    rowset('importers', { phase: text(16), importer: text(128), id: label, suffix: label }),
    rowset('tags', { value: text(256), creator: flag }, asset),
  ], [
    branch('favorite', { ...asset, ...expected }),
    branch('tag', { ...asset, tag, ...expected }),
    branch('select', asset), branch('release', { selection: ticket }),
  ], 3);

  const choice = (...values) => ({ type: 'string', enum: values });
  const list = (items, maxItems) => ({ type: 'array', items, maxItems });
  const tool = { active: flag, ticket: nullable(ticket) };
  const node = { ticket, node: entity };
  const end = { ...node, edge: entity };
  const amount = { expected: quantity, desired: quantity };
  const changeName = { expected: text(64), desired: text(64) };
  const checksum = { type: 'string', minLength: 64, maxLength: 64 };
  const vector = object({ x: quantity, y: quantity, z: quantity });
  const geometry = choice('Flat', 'Slope', 'FreeForm');
  operations('nodes', [
    branch('state'), branch('ends', { node: entity, page }),
  ], [
    branch('state', {
      scope, ...tool, node: nullable(entity), mode: label, style: label, styles: list(text(64), 32),
      geometry: nullable(geometry), geometries: list(geometry, 3), nodeShift: nullable(number(-32, 32)),
      ends: count, crosswalks: list(text(64), 16), supports: list(text(64), 16),
    }),
    rowset('ends', {
      edge: entity, start: flag, main: flag, protected: flag, modified: flag, crosswalk: text(64), hasCrosswalk: nullable(flag),
      offset: quantity, minOffset: quantity, maxOffset: quantity, shift: quantity,
      rotate: quantity, minRotate: quantity, maxRotate: quantity, width: quantity,
      stretch: quantity, twist: quantity, slope: quantity, deltaHeight: quantity, followSlope: flag,
      leftFlatEnd: flag, rightFlatEnd: flag, lanes: count, length: quantity,
      geometry, keepDefaults: flag, endpoint: vector, controlPoint: vector,
      originalEndpoint: vector, originalControlPoint: vector, oppositeOverrides: flag,
    }, { node: entity, digest: checksum }),
  ], [
    branch('open'), branch('select', node), branch('style', { ...node, ...changeName }),
    branch('nodeMode', { ...node, digest: checksum, desired: geometry }),
    branch('endMode', { ...end, digest: checksum, desired: geometry }),
    branch('nodeShift', { ...node, digest: checksum, desired: number(-32, 32) }),
    branch('resetEnd', { ...end, digest: checksum }), branch('resetNode', { ...node, digest: checksum }),
    branch('allCrosswalks', { ...node, digest: checksum, desired: text(64) }),
    branch('adjust', { ...end, field: choice('offset', 'shift', 'rotate', 'stretch', 'twist', 'slope', 'deltaHeight'), ...amount }),
    branch('option', { ...end, field: choice('followSlope', 'leftFlatEnd', 'rightFlatEnd'), ...expected }),
    branch('crosswalk', { ...end, ...changeName }), branch('release', { ticket }),
  ], 3, 2);

  const modes = choice('AddNode', 'RemoveNode', 'SlideNode', 'SuperNode', 'ShapeSlope', 'ShapeCurve',
    'Connect', 'Parallel', 'Generate');
  const parameter = { ticket, key: text(128) };
  const settings = choice('snaps', 'targets', 'views');
  const worldPoint = object({ ...point.properties, y: quantity });
  const networkPoint = object({ position: worldPoint, ref: nullable(entity), curvePosition: quantity, elevation: quantity });
  operations('networks', [
    branch('state'), branch('modes'), branch('parameters', { page }), branch('selection', { page }),
    branch('filters', { field: settings, page }), branch('points'),
    branch('choices', { key: text(128), page }), branch('eligible', { ref: entity }),
    branch('preview', { page }),
  ], [
    branch('state', {
      scope, ...tool, mode: nullable(modes), phase: label, selection: count, pathNodes: count, pathEdges: count,
      parameters: count, snaps: label, availableSnaps: label, targets: label, availableTargets: label,
      views: label, availableViews: label, anarchy: flag, manual: flag, allowed: flag, ready: flag,
    }),
    branch('modes', { scope, entries: list(object({ mode: modes, available: flag }), 9) }),
    branch('points', { scope, mode: modes, entries: list(networkPoint, 2) }),
    rowset('filters', { name: text(128), enabled: flag }, { field: settings }),
    rowset('parameters', {
      key: text(128), name: label, type: text(64), visible: flag, editable: flag, persistent: flag,
      value: label, number: nullable(quantity), minimum: nullable(quantity), maximum: nullable(quantity),
      scale: nullable(quantity), asset: nullable(entity),
      handle: nullable(object({ ref: entity, value: worldPoint, origin: nullable(worldPoint), axis: nullable(worldPoint) })),
    }),
    rowset('selection', { ref: entity, role: text(32) }),
    rowset('choices', { name: text(128), value: integer(-2147483648) }, { key: text(128) }),
    branch('eligible', { scope, ref: entity, eligible: flag, selected: flag }),
    rowset('preview', {
      ref: entity, original: nullable(entity), prefab: nullable(entity), flags: label, cost: quantity, type: text(32),
      geometry: list(worldPoint, 4),
    }, { cost: quantity, digest: checksum, ready: flag, reason: nullable(text(64)) }),
  ], [
    branch('open', { mode: modes }),
    branch('number', { ...parameter, ...amount }), branch('option', { ...parameter, ...expected }),
    branch('choice', { ...parameter, ...changeName }),
    branch('handle', { ...parameter, ref: entity, expected: worldPoint, desired: point }),
    branch('asset', { ...parameter, expected: nullable(entity), ...asset }),
    branch('filter', { ticket, field: settings, name: text(128), ...expected }),
    branch('point', { ticket, point, previous: nullable(point) }), branch('undoPoint', { ticket, point }),
    branch('split', { ticket, edge: entity, fraction: number(0, 1) }),
    branch('merge', node),
    branch('select', { ticket, ref: entity, previous: nullable(entity) }),
    branch('back', { ticket, ref: entity }),
    branch('apply', { ticket, digest: checksum, maxCost: number(0, 1e12) }),
    branch('release', { ticket }),
  ], 3, 3);

  const lightGroup = { group: entity };
  const lights = { ticket, ...lightGroup, digest: checksum };
  const phaseIndex = integer(0, 15);
  const phase = { ...lights, index: phaseIndex };
  const phaseOptions = ['prioritiseTrack', 'prioritisePublicCar', 'prioritisePedestrian', 'linkedWithNextPhase'];
  const weights = ['targetDurationMultiplier', 'carLaneOccupiedMultiplier', 'trackLaneOccupiedMultiplier',
    'pedestrianLaneOccupiedMultiplier', 'intervalFactor'];
  const maskRole = choice('edge', 'lane');
  const mask = integer(0, 65535);
  const lightName = nullable(text(61));
  operations('lights', [
    branch('state'), branch('node', { ref: entity }), branch('group', lightGroup),
    branch('members', { ...lightGroup, page }), branch('phases', { ...lightGroup, page }),
    branch('masks', { ...lightGroup, node: entity, role: maskRole, page }),
  ], [
    branch('state', { scope, ...tool, mode: text(32), group: nullable(entity), display: integer(-1, 15) }),
    branch('node', { scope, ref: entity, signal: flag, selectable: flag, group: nullable(entity) }),
    branch('group', { scope, ...lightGroup, digest: checksum, name: label, members: count, phases: count,
      current: integer(-1, 15), manual: integer(-1, 15), timer: count, target: quantity, updateInterval: count }),
    rowset('members', { ref: entity, signal: flag, edges: count, lanes: count }, lightGroup),
    rowset('phases', { index: phaseIndex, name: lightName, template: lightName, bound: flag,
      minimumDuration: mask, maximumDuration: mask, priority: integer(-2147483648), turnsSinceLastRun: mask,
      carLaneOccupied: mask, publicCarLaneOccupied: mask, trackLaneOccupied: mask, pedestrianLaneOccupied: mask,
      ...Object.fromEntries(weights.map(w => [w, quantity])), ...Object.fromEntries(phaseOptions.map(p => [p, flag])),
    }, lightGroup),
    rowset('masks', { ref: entity, perLane: flag, car: list(mask, 4), publicCar: list(mask, 4), track: list(mask, 4),
      pedestrians: list(mask, 2) }, { ...lightGroup, node: entity, role: maskRole }),
  ], [
    branch('open'), branch('select', { ticket, node: entity, group: entity }), branch('create', { ticket, node: entity }),
    branch('member', { ...lights, node: entity, action: choice('add', 'remove') }),
    branch('rename', { ...lights, expected: label, desired: label }),
    branch('display', { ...lights, index: integer(-1, 15) }),
    branch('generate', lights), branch('append', lights), branch('copy', phase),
    branch('remove', phase), branch('swap', { ...phase, other: phaseIndex }),
    branch('duration', { ...phase, minimum: integer(0, 30), maximum: integer(5, 300) }),
    branch('weight', { ...phase, field: choice(...weights), value: number(.1, 10) }),
    branch('option', { ...phase, field: choice(...phaseOptions), value: flag }),
    branch('phaseName', { ...phase, value: lightName }),
    branch('mask', { ...lights, node: entity, role: maskRole, ref: entity,
      category: choice('car', 'publicCar', 'track', 'pedestrian', 'stopLine', 'nonStopLine'),
      direction: choice('left', 'straight', 'right', 'uTurn', 'crossing'), expected: mask, desired: mask }),
    branch('perLane', { ...lights, node: entity, edge: entity, ...expected }), branch('release', { ticket }),
  ]);

  const trafficMode = choice('LaneConnector', 'Priorities');
  const priorityMode = choice('None', 'Yield', 'Stop', 'Priority', 'Reset');
  const overlayMode = choice('LaneGroup', 'Lane');
  const resetMode = choice('RemoveUTurns', 'RemoveUnsafe', 'ResetToVanilla');
  const trafficPage = { node: entity, page };
  operations('traffic', [
    branch('state'), branch('connectors', trafficPage), branch('links', trafficPage),
    branch('priorities', trafficPage), branch('rules', trafficPage),
  ], [
    branch('state', { scope, ...tool, mode: nullable(trafficMode), node: nullable(entity), phase: label,
      allowed: flag, priority: nullable(priorityMode), overlay: nullable(overlayMode), modifiers: label, preview: label,
      digest: nullable(checksum), source: nullable(entity), target: nullable(entity), affected: count }),
    rowset('connectors', { ref: entity, edge: entity, lane: count, type: text(64), vehicles: label,
      group: integer(-2147483648), carriageway: integer(-2147483648), position: point }, { node: entity }),
    rowset('links', { source: entity, target: nullable(entity), from: entity, to: entity, sourceLane: count,
      targetLane: count, method: label, unsafe: flag, forbidden: flag }, { node: entity }),
    rowset('priorities', { ref: entity, edge: entity, lane: count, group: integer(-2147483648),
      carriageway: integer(-2147483648), handleGroup: integer(-2147483648), current: text(64), original: text(64) },
      { node: entity }),
    rowset('rules', { edge: entity, start: flag, lane: count, priority: label, connections: nullable(count) }, { node: entity }),
  ], [
    branch('open', { mode: trafficMode }), branch('select', node),
    branch('priorityMode', { ticket, expected: priorityMode, desired: priorityMode }),
    branch('overlay', { ticket, expected: overlayMode, desired: overlayMode }),
    branch('preview', { ...node, action: resetMode }),
    branch('priority', { ...node, handle: entity, expected: text(64), desired: priorityMode, overlay: overlayMode }),
    branch('connection', { ...node, source: entity, target: entity, ...expected }),
    branch('cancel', node), branch('apply', { ...node, action: choice('Priority', 'Connection', 'RemoveUTurns', 'RemoveUnsafe', 'ResetToVanilla'), digest: checksum }),
    branch('release', { ticket }),
  ]);


  const adjust = { selection: ticket, ...amount, step: number(0.001, 10) };
  const channel = choice('left', 'right', 'composition');
  operations('anarchy', [
    branch('state'), branch('checks', { page }), branch('upgrades', { channel, page }),
  ], [
    branch('state', {
      scope, selection: nullable(ticket), activeTool: label, enabled: flag, ignoreErrors: flag,
      disabledChecks: count, multipleUniques: flag, automaticBulldozer: flag, objectOptions: flag,
      elevation: quantity, step: quantity, variance: quantity, varianceStep: quantity, locked: flag,
      networkOptions: flag, replaceLeft: flag, replaceRight: flag, replaceComposition: flag,
      preventCulling: flag, refreshPending: flag, refreshFrames: count,
    }),
    rowset('checks', { name: text(128), policy: text(32), disabled: flag }),
    rowset('upgrades', { name: text(64), available: flag, enabled: flag }, { channel, digest: checksum }),
  ], [
    branch('refresh'), branch('elevation', adjust), branch('variance', adjust),
    branch('step', { selection: ticket, variance: flag, ...amount }),
    branch('lock', { selection: ticket, ...expected }),
    branch('upgrade', { selection: ticket, digest: checksum, channel, name: text(64), ...expected }),
  ]);

  const dozerTarget = choice('Vanilla', 'Areas', 'Markers', 'Lanes');
  const dozerTool = choice('main', 'parts');
  const dozerGroup = { owner: entity, page };
  operations('bulldozer', [
    branch('state'), branch('members', dozerGroup), branch('suppressed', dozerGroup),
    branch('preview', { ref: entity, page }),
  ], [
    branch('state', {
      scope, ...tool, mode: nullable(dozerTool), target: text(48), selection: text(32), selected: nullable(entity),
      filters: list(text(32), 8), areas: label, markers: label, upgradeIsMain: flag, bypassConfirmation: flag,
      ignoreErrors: flag, automaticAnarchy: flag, allowExtensions: flag, allowNetworks: flag,
      autoBranding: flag, autoFences: flag, autoGrass: flag,
    }),
    rowset('members', {
      ref: entity, prefab: nullable(entity), name: label, category: text(40), role: text(32),
      removable: flag, reason: label, suppressed: flag,
    }, { owner: entity }),
    rowset('suppressed', { record: entity, prefab: nullable(entity), name: label, valid: flag }, { owner: entity }),
    rowset('preview', { ref: entity, role: text(32), category: text(40), prefab: nullable(entity), cost: quantity }, {
      ref: entity, owner: nullable(entity), digest: checksum, ready: flag, reason: label, suppressed: count,
      cost: quantity, refund: quantity, selection: text(32),
    }),
  ], [
    branch('open', { mode: dozerTool }),
    branch('target', { ticket, expected: dozerTarget, desired: dozerTarget }),
    branch('filter', { ticket, name: choice('Networks', 'Buildings', 'Trees', 'Plants', 'Decals', 'Props', 'Surfaces', 'All'), ...expected }),
    branch('option', { ticket, field: choice('areas', 'markers', 'selection'), ...changeName }),
    branch('upgrade', { ticket, ...expected }), branch('select', { ticket, ref: entity }),
    branch('apply', { ticket, ref: entity, digest: checksum, maxCost: number(0, 1e12) }),
    branch('release', { ticket }),
  ]);

  const moveMode = choice('single', 'marquee');
  const moveFilter = choice('buildings', 'plants', 'decals', 'props', 'surfaces', 'nodes', 'segments', 'netlanes');
  const pose = nullable(object({ ...worldPoint.properties, heading: nullable(quantity) }));
  const moveItem = {
    ref: entity, prefab: nullable(entity), identity: text(32), pose,
    selected: flag, selectable: flag, reason: label,
  };
  const motion = { oneOf: [
    branch('transform', { x: number(-2048, 2048), y: number(-512, 512), z: number(-2048, 2048), degrees: number(-360, 360) }),
    branch('terrainHeight'), branch('objectHeight', { anchor: entity }),
    branch('rotateAtCenter', { anchor: entity }), branch('rotateInPlace', { anchor: entity }),
  ] };
  operations('move', [
    branch('state'), branch('inspect', { ref: entity }), branch('selection', { page }),
    branch('search', { center: point, radius: number(1, 256), page }),
    branch('preview', { motion, page }),
  ], [
    branch('state', {
      scope, ...tool, status: text(40), phase: text(40), mode: moveMode, manipulating: flag,
      filtering: flag, filters: list(moveFilter, 8), selected: count, full: count, center: pose,
      selection: checksum, queuedUndo: flag, queuedRedo: flag, undo: nullable(checksum), redo: nullable(checksum),
    }),
    branch('inspect', { scope, item: object(moveItem) }),
    rowset('selection', moveItem, { selection: checksum }),
    rowset('search', moveItem, { center: point, radius: quantity }),
    rowset('preview', {
      ref: entity, prefab: nullable(entity), identity: text(32), role: text(32),
      origin: pose, predicted: pose, lanes: count, related: nullable(entity),
    }, { selection: checksum, digest: checksum, ready: flag, reason: label }),
  ], [
    branch('open'), branch('mode', { ticket, expected: moveMode, desired: moveMode }),
    branch('filtering', { ticket, ...expected }), branch('filter', { ticket, name: moveFilter, ...expected }),
    branch('select', { ticket, selection: checksum, refs: list(entity, 32) }),
    branch('apply', { ticket, digest: checksum, motion }),
    branch('undo', { ticket, digest: checksum }), branch('redo', { ticket, digest: checksum }),
    branch('release', { ticket }),
  ]);

  const builderMode = choice('newTemplate', 'derive', 'editTemplate');
  const crossSection = object({
    digest: checksum, type: text(48), name: label, category: text(160), addons: text(512),
    speedKph: nullable(quantity), width: quantity, lanes: count, zoning: flag, reason: label,
  });
  const draft = { ticket, draft: checksum };
  const sectionKey = { key: text(256), group: flag };
  const optionId = integer(-2147483648);
  const slot = nullable(count);
  operations('builder', [
    branch('state'), branch('templates', { page }), branch('inspect', { ref: entity }),
    branch('lanes', { page }), branch('options', { lane: slot, page }),
    branch('palette', { search: label, customOnly: flag, page }), branch('impact', { page }),
  ], [
    branch('state', {
      scope, ...tool, stage: text(48), mode: nullable(builderMode), source: nullable(entity),
      draft: nullable(crossSection), leftHandTraffic: flag, normal: flag,
    }),
    rowset('templates', { ref: entity, type: text(48), name: label, category: text(160), lanes: count, locked: flag }),
    branch('inspect', { scope, ref: entity, prefab: entity, edge: flag, custom: flag, design: crossSection }),
    rowset('lanes', {
      index: slot, key: nullable(text(256)), group: flag, resolved: nullable(text(256)), name: label, width: quantity,
      edge: flag, placeholder: flag, invert: flag, noDirection: flag, twoWay: flag,
    }, { draft: checksum }),
    rowset('options', {
      section: optionId, title: label, id: optionId, name: label, selected: flag, disabled: flag,
      adjustable: flag, value: label,
    }, { lane: slot, draft: checksum }),
    rowset('palette', {
      ...sectionKey, name: label, type: text(80), edge: flag, custom: flag, restricted: flag,
    }, { draft: checksum }),
    rowset('impact', {
      ref: entity, prefab: entity, role: choice('direct', 'endpoint', 'adjacent'),
      start: nullable(entity), end: nullable(entity), lanes: count, blocks: count, width: nullable(quantity),
    }, {
      mode: builderMode, source: entity, draft: checksum, digest: checksum, instances: count,
      refresh: count, ready: flag, reason: label,
    }),
  ], [
    branch('open', { mode: builderMode, ref: entity, original: checksum }),
    branch('rename', { ...draft, name: text(128) }),
    branch('option', { ...draft, lane: slot, section: optionId, id: optionId, step: integer(-1, 1) }),
    branch('duplicate', { ...draft, index: count }),
    branch('layout', { ...draft, lanes: list({ oneOf: [branch('existing', { index: count }), branch('add', sectionKey)] }, 64) }),
    branch('apply', { ticket, mode: builderMode, digest: checksum, instances: count }),
    branch('release', { ticket }),
  ]);

  const refPage = { ref: entity, page };
  const member = {
    slot: count, prefab: nullable(entity), name: label, type: text(40), flags: nullable(text(512)),
    start: nullable(optionId), end: nullable(optionId), snapStart: flag, snapEnd: flag,
    heading: nullable(quantity), geometry: list(vector, 4),
  };
  const transform = { position: vector, heading: quantity, elevation: quantity };
  operations('placement', [
    branch('asset', { ref: entity }), branch('requirements', refPage), branch('parts', refPage),
    branch('meshes', refPage), branch('materials', refPage), branch('instance', { ref: entity }),
    branch('state'), branch('preview', { selection: ticket, page }),
  ], [
    branch('asset', {
      scope, ref: entity, name: label, type: text(96), source: nullable(text(16)),
      locked: flag, available: nullable(flag), size: nullable(vector), flags: nullable(text(512)),
      widthCells: nullable(count), depthCells: nullable(count), cost: nullable(quantity), upkeep: nullable(quantity),
      networks: count, lanes: count, objects: count, areas: count, meshes: count, requirements: count,
      variants: count, nativeId: nullable(text(512)),
    }),
    rowset('requirements', {
      ref: nullable(entity), name: label, type: label, locked: nullable(flag), requireAll: flag, requireAny: flag,
      progress: nullable(optionId),
    }, { ref: entity }),
    rowset('parts', member, { ref: entity }),
    rowset('meshes', {
      ref: entity, name: label, offset: vector, heading: quantity, min: vector, max: vector,
      flags: text(512), decal: flag, layers: label, priority: nullable(optionId), materials: count,
    }, { ref: entity }),
    rowset('materials', { slot: count, name: label, resolved: flag }, { ref: entity }),
    branch('instance', {
      scope, ref: entity, prefab: entity, type: text(48), owner: nullable(entity), parent: nullable(entity),
      position: vector, heading: quantity, networks: count, objects: count, areas: count,
    }),
    branch('state', {
      scope, active: flag, mode: label, selection: nullable(ticket), prefab: nullable(entity), normal: flag,
      target: nullable(object(transform)), allowed: flag,
    }),
    rowset('preview', {
      ref: entity, prefab: nullable(entity), original: nullable(entity), type: text(48), flags: text(256),
      name: label,
      start: nullable(entity), end: nullable(entity), owner: nullable(entity), geometry: list(vector, 4),
      heading: nullable(quantity), cost: quantity, error: flag,
    }, {
      selection: ticket, prefab: entity, digest: checksum, ready: flag, reason: label, cost: quantity,
      refund: quantity, target: object(transform),
    }),
  ], [
    branch('target', { selection: ticket, point, degrees: number(-360, 360) }),
    branch('apply', { selection: ticket, digest: checksum, maxCost: number(0, 1e12) }),
    branch('clear', { selection: ticket }),
  ], 2);

  operations('placemaker', [
    branch('state'), branch('recipes', { page }), branch('layers', { page }),
    branch('controls', { path: text(160), page }), branch('options', { ...control, page }),
    branch('issues', { page }), branch('audit', { page }), branch('boundary', { page }), branch('groups', { page }), branch('members', { groupId, page }),
    branch('networks', { build: integer(1), page }),
  ], [
    branch('state', {
      scope, active: flag, owned: flag, ticket: nullable(ticket), activeTool: label, stage: text(32),
      initialized: flag, recipeId: label, modified: flag, selected: flag, areaClosed: flag,
      points: count, areaM2: quantity, inputRevision: count, planning: flag,
      primary: text(32), primaryEnabled: flag, reason: label, requiredStep: label, marker: label,
      anarchy: flag, ungrouped: flag, editingGroup: nullable(groupId), building: flag, progress: number(0, 1),
      buildFailure: label, lastGroup: nullable(groupId), completedBuilds: count,
      plan: nullable(object({
        revision: count, ready: flag, stale: flag, errors: flag, empty: flag, refused: flag,
        canAfford: flag, estimate: quantity, temporaryCost: nullable(quantity), cost: quantity, upkeep: quantity, layers: count, buildings: count, networks: count,
        objects: count, surfaces: count, areas: count, terraform: count, water: count, zoning: count,
        clearPreview: count, clearUnderRoads: count, existingBuildings: count, ghostDropped: count,
        blockReason: nullable(text(64)), preview: nullable(ticket),
      })),
      audit: nullable(object({ planned: count, built: count, leftOut: count, kept: count })),
      settlement: nullable(object({ groupId: nullable(groupId), before: quantity, after: quantity, sameFrame: flag,
        estimate: quantity, reserved: quantity, maxCost: quantity, upkeep: nullable(quantity), maxUpkeep: quantity,
        plannedNetworks: count, verifiedNetworks: count })),
    }),
    rowset('recipes', {
      id: text(128), layer: label, name: label, nameKey: label, descriptionKey: label, custom: flag, hidden: flag,
    }),
    rowset('layers', { path: text(160), layer: text(128), target: label, enabled: flag, markers: count, controls: count }),
    rowset('controls', {
      id: text(128), kind: text(64), titleKey: label, unit: label, current: nullable(text(256)),
      min: nullable(quantity), max: nullable(quantity), step: nullable(quantity), optionCount: count,
      locked: flag, unavailable: label, adjustable: flag,
    }, { path: text(160) }),
    rowset('options', { value: text(256), labelKey: label, retired: flag }, control),
    rowset('issues', { layer: label, severity: label, key: text(160), dropped: flag, at: nullable(point) }),
    rowset('boundary', { x: quantity, y: quantity, z: quantity }),
    rowset('audit', { item: label, prefab: nullable(text(256)), reason: text(128), count, at: nullable(point) }, { groupId: nullable(groupId) }),
    rowset('networks', { ref: entity, published: flag, linked: flag }),
    rowset('groups', {
      groupId, recipeId: label, nameKey: label, name: label, upkeep: quantity,
      memberCount: count, primaryMembers: count, removing: flag, missing: flag, owner: nullable(entity),
    }),
    rowset('members', { ref: entity, published: flag, prefab: label }, { groupId }),
  ], [
    branch('open'),
    branch('outline', { ...design, points: { type: 'array', minItems: 3, maxItems: 96, items: point } }),
    branch('block', { ...design, at: point }),
    branch('number', { ticket, ...control, value: quantity }),
    branch('toggle', { ticket, ...control, value: flag }),
    branch('choice', { ticket, ...control, value: text(256) }),
    branch('marker', { ticket, step: text(160), near: point }),
    branch('build', { preview: ticket, maxCost: number(0, 1e12), maxUpkeep: number(0, 1e12) }),
    branch('cancel', { ticket }),
    branch('renameGroup', { groupId, expectedName: label, name: text(128), revision: count }),
  ], 3);
}
