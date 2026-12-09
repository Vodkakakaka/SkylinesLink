import test from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdirSync, mkdtempSync, readFileSync, realpathSync, rmSync, rmdirSync, unlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { archiveFiles, fingerprint, verifyOutgoingSource } from './core.mjs';
import { managedNames, managedComponentIndex, meetsMinimumVersion, rejectPrivatePrefixes, requireInspectedBytes, validateManagedClosure, validateOutputInventory, validateSourcePath } from './core-policy.mjs';

test('开发工具接受同大版本内的基线及更高稳定版本，拒绝跨大版本、旧版及预发布版', () => {
  for (const actual of ['v26.13.0', '26.13.1', '26.14.0'])
    assert.equal(meetsMinimumVersion(actual, '>=26.13.0 <27'), true);
  for (const actual of ['27.0.0', '26.12.99', '25.99.99', '26.13.0-rc.1', 'invalid'])
    assert.equal(meetsMinimumVersion(actual, '>=26.13.0 <27'), false);
  for (const actual of ['12.16.1', '12.21.0', '12.99.0'])
    assert.equal(meetsMinimumVersion(actual, '>=12.16.1 <13'), true);
  for (const actual of ['13.0.0', '12.16.0', '12.21.0-rc.1'])
    assert.equal(meetsMinimumVersion(actual, '>=12.16.1 <13'), false);
});

test('Core 源码保留实际使用的工具和包管理配置', () => {
  validateSourcePath('tests/integration/clients/dsh-config-reader.cjs', '100644');
  validateSourcePath('tools/verification/silent-game-start.psm1', '100644');
  validateSourcePath('pnpm-workspace.yaml', '100644');
  validateSourcePath('src/desktop/SkylinesLink.Setup/app.manifest', '100644');
  assert.throws(() => validateSourcePath('src/unowned.manifest', '100644'), /CORE_SOURCE_EXTENSION/);
});

const root = resolve(import.meta.dirname, '../..');

test('两个发行入口共用同一清单，额外文件和内容漂移拒绝生成成功结果', { skip: process.platform !== 'win32' }, () => {
  const artifacts = join(root, 'artifacts');
  mkdirSync(artifacts, { recursive: true });
  const temp = realpathSync.native(mkdtempSync(join(artifacts, 'sl-carrier 完整 ')));
  const core = join(temp, 'core');
  const host = join(core, 'host');
  const payload = join(host, 'host.cjs');
  const manifest = join(core, 'core-manifest.json');
  const extra = join(core, '.local-settings.json');
  const installer = join(temp, 'SkylinesLink-12.34.56-win-x64.zip');
  const digest = value => createHash('sha256').update(value).digest('hex');
  const contents = 'trusted host bytes';
  mkdirSync(host, { recursive: true });
  try {
    writeFileSync(payload, contents);
    const sourceCommit = 'a'.repeat(40);
    const fixture = { version: '12.34.56', sourceCommit, files: [{ path: 'host/host.cjs', sha256: digest(contents) }] };
    const manifestText = JSON.stringify(fixture);
    writeFileSync(manifest, manifestText);
    const pack = () => spawnSync('pwsh', ['-NoProfile', '-NonInteractive', '-File', join(root, 'tools/release/installer-zip.ps1'),
      '-CorePath', core, '-ZipPath', installer, '-ManifestSha256', digest(manifestText)], { encoding: 'utf8', windowsHide: true });
    const verify = hash => spawnSync(process.execPath, [join(root, 'tools/release/core.mjs'), 'verify-package',
      installer, hash], { encoding: 'utf8', windowsHide: true });

    const packed = pack();
    assert.equal(packed.status, 0, packed.stderr);
    const acceptedZip = readFileSync(installer);
    const acceptedHash = digest(acceptedZip);
    const verified = verify(acceptedHash);
    assert.equal(verified.status, 0, verified.stderr);
    assert.deepEqual(JSON.parse(verified.stdout), { kind: 'core-package-verification', version: fixture.version,
      sourceCommit, coreManifestSha256: digest(manifestText), installerSha256: acceptedHash, payloadFiles: 1 });
    assert.deepEqual(readFileSync(installer), acceptedZip);

    writeFileSync(payload, 'changed host bytes');
    assert.match(verify(acceptedHash).stderr, /CORE_CARRIER_FILE_HASH/);
    writeFileSync(payload, contents);
    writeFileSync(manifest, JSON.stringify({ ...fixture, sourceCommit: 'b'.repeat(40) }));
    assert.match(verify(acceptedHash).stderr, /CORE_CARRIER_FILE_HASH/);
    writeFileSync(manifest, manifestText);
    writeFileSync(installer, Buffer.concat([acceptedZip, Buffer.from('unexpected bytes')]));
    assert.match(verify(acceptedHash).stderr, /CORE_CARRIER_INSTALLER_HASH/);

    unlinkSync(installer);
    writeFileSync(extra, '{}');
    assert.match(pack().stderr, /CORE_CARRIER_FILE_SET/);
    unlinkSync(extra);
    writeFileSync(payload, 'changed host bytes');
    const changed = pack();
    assert.notEqual(changed.status, 0);
    assert.match(changed.stderr, /CORE_CARRIER_FILE_HASH/);
  } finally {
    for (const file of [installer, extra, manifest, payload]) {
      try { unlinkSync(file); } catch (error) { if (error.code !== 'ENOENT') throw error; }
    }
    rmdirSync(host);
    rmdirSync(core);
    rmdirSync(temp);
  }
});
test('发行源码历史拒绝合并分支曾提交且已删除的私有文件', () => {
  const temporaryRoot = realpathSync(tmpdir());
  const repository = mkdtempSync(join(temporaryRoot, 'sl-source-range-'));
  const git = (...args) => {
    const result = spawnSync('git', args, { cwd: repository, windowsHide: true, encoding: 'utf8' });
    assert.equal(result.status, 0, result.stderr);
    return result.stdout.trim();
  };
  const head = () => git('rev-parse', 'HEAD');
  const commit = message => git('commit', '-m', message);
  try {
    git('init', '-b', 'main');
    git('config', 'user.name', 'Source fixture');
    git('config', 'user.email', 'fixture@example.invalid');
    git('config', 'commit.gpgsign', 'false');
    const readme = join(repository, 'README.md');
    writeFileSync(readme, 'original public source\n');
    git('add', 'README.md');
    commit('Public base');
    const base = head();
    git('switch', '-c', 'closed-branch');
    mkdirSync(join(repository, '.local'));
    writeFileSync(join(repository, '.local/notes.md'), 'fixture notes\n');
    git('add', '-f', '.local/notes.md');
    commit('Temporary private file');
    git('rm', '.local/notes.md');
    commit('Remove temporary file from the tree');
    git('switch', 'main');
    writeFileSync(readme, 'updated public source\n');
    git('add', 'README.md');
    commit('Update public file');
    assert.deepEqual(verifyOutgoingSource(repository, base, head(), []),
      { base, commits: 1, checkedBlobs: 1 });
    git('merge', '--no-ff', 'closed-branch', '-m', 'Merge completed work');
    assert.equal(git('ls-tree', '-r', '--name-only', head()), 'README.md');
    assert.throws(() => verifyOutgoingSource(repository, base, head(), []), /CORE_PRIVATE_SOURCE/);
  } finally {
    assert.equal(realpathSync(repository), repository);
    assert.ok(repository.startsWith(join(temporaryRoot, 'sl-source-range-')));
    rmSync(repository, { recursive: true });
  }
});

test('CI 运行 Core 同一套源码校验', () => {
  const workflow = readFileSync(resolve(root, '.github/workflows/foundation.yml'), 'utf8');
  const pkg = JSON.parse(readFileSync(resolve(root, 'package.json'), 'utf8'));
  assert.equal(pkg.scripts['verify:release-source'], 'node tools/release/core.mjs verify-source');
  assert.match(workflow, /run: pnpm verify:release-source/);
  assert.doesNotMatch(workflow, /source-preview|SOURCE_PREVIEW_CHECKS/);
});
test('SDK选择保持当前LTS系列内的更高feature band/patch，真实解析满足最低稳定版', () => {
  const { sdk } = JSON.parse(readFileSync(resolve(root, 'global.json'), 'utf8'));
  const runtime = JSON.parse(readFileSync(resolve(root, 'tools/release/runtime-inputs.json'), 'utf8')).dotnet.version;
  assert.equal(sdk.rollForward, 'latestFeature'); assert.equal(sdk.allowPrerelease, false);
  const series = sdk.version.split('.').slice(0, 2).join('.');
  assert.equal(series, runtime.split('.').slice(0, 2).join('.'));
  const result = spawnSync('dotnet', ['--version'], { cwd: root, windowsHide: true, encoding: 'utf8', timeout: 30000 });
  assert.equal(result.error, undefined); assert.equal(result.status, 0, result.stderr);
  const actual = result.stdout.trim();
  assert.equal(actual.split('.').slice(0, 2).join('.'), series);
  assert.ok(meetsMinimumVersion(actual, `>=${sdk.version}`));
});
test('NativeAOT真实MSBuild解析的编译器、链接器、框架与运行库对应已审许可版本', () => {
  const expected = JSON.parse(readFileSync(resolve(root, 'tools/release/runtime-inputs.json'), 'utf8')).dotnet.version;
  const inspect = (project, aot) => {
    const result = spawnSync('dotnet', ['msbuild', project, '-nologo', '-target:ProcessFrameworkReferences',
      `-p:PublishAot=${aot}`, `-p:SelfContained=${aot}`, '-p:RuntimeIdentifier=win-x64',
      '-getProperty:RuntimeFrameworkVersion', '-getItem:RuntimePack,TargetingPack,PackageReference,PackageDownload'],
    { cwd: root, windowsHide: true, encoding: 'utf8', timeout: 30000, maxBuffer: 2 * 1024 * 1024 });
    assert.equal(result.error, undefined); assert.equal(result.status, 0, result.stdout + result.stderr);
    return JSON.parse(result.stdout);
  };
  const selected = (items, id) => { const rows = items.filter(row => row.Identity === id); assert.equal(rows.length, 1, id); return rows[0]; };
  for (const name of ['Launcher', 'Setup']) {
    const graph = inspect(`src/desktop/SkylinesLink.${name}/SkylinesLink.${name}.csproj`, true);
    assert.equal(selected(graph.Items.TargetingPack, 'Microsoft.NETCore.App').NuGetPackageVersion, expected);
    assert.equal(selected(graph.Items.RuntimePack, 'Microsoft.NETCore.App.Runtime.win-x64').NuGetPackageVersion, expected);
    for (const id of ['Microsoft.DotNet.ILCompiler', 'Microsoft.NET.ILLink.Tasks'])
      assert.equal(selected(graph.Items.PackageReference, id).Version, expected);
    for (const id of ['Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.NETCore.App.Runtime.NativeAOT.win-x64', 'runtime.win-x64.Microsoft.DotNet.ILCompiler'])
      assert.equal(selected(graph.Items.PackageDownload, id).Version, `[${expected}]`);
    assert.equal(graph.Properties.RuntimeFrameworkVersion, expected);
  }
  const ordinary = inspect('src/desktop/SkylinesLink.Setup/SkylinesLink.Setup.csproj', false);
  assert.equal(ordinary.Properties.RuntimeFrameworkVersion, '', 'ordinary development does not acquire a self-contained runtime pin');
  assert.equal(selected(ordinary.Items.TargetingPack, 'Microsoft.NETCore.App').NuGetPackageVersion, expected);
});
const informationalVersion = '0.1.0-dev.0+' + 'a'.repeat(40);
const records = () => managedNames.map((name, index) => ({ name, file: `${name}.dll`, managed: true, version: '0.1.0.0', probeTypePresent: false,
  informationalVersion, buildMode: null, moduleId: 'a'.repeat(30) + String(index + 1).padStart(2, '0'),
  size: 4096 + index, sha256: 'b'.repeat(62) + String(index + 1).padStart(2, '0'),
  references: name === 'SkylinesLink.Mod' ? ['mscorlib', 'Game', 'Colossal.IO.AssetDatabase', 'Colossal.Mathematics', 'SkylinesLink.Application'] : ['netstandard', 'Newtonsoft.Json'] }));

test('实际闭包策略拒绝probe、反向引用、未知依赖和错版身份', () => {
  validateManagedClosure(records(), '0.1.0.0', informationalVersion);
  for (const reference of [
    'Colossal.Collections', 'Colossal.UI', 'Colossal.UI.Binding', 'ICSharpCode.SharpZipLib',
    'UnityEngine.AudioModule', 'Unity.RenderPipelines.Core.Runtime', 'Unity.RenderPipelines.HighDefinition.Runtime',
  ]) {
    const value = records();
    value[3].references.push(reference);
    validateManagedClosure(value, '0.1.0.0', informationalVersion);
    value[1].references.push(reference);
    assert.throws(() => validateManagedClosure(value, '0.1.0.0', informationalVersion), /CORE_ASSEMBLY_REFERENCE/);
  }
  for (const mutate of [
    value => { value[3].probeTypePresent = true; },
    value => { value[0].references.push('Game'); },
    value => { value[0].references.push('Colossal.IO.AssetDatabase'); },
    value => { value[1].references.push('Colossal.Mathematics'); },
    value => { value[3].references.push('SkylinesLink.Setup'); },
    value => { value[3].references.push('ThirdParty.Private.Mod'); },
    value => { value[3].references.push('Unity.RenderPipelines.Universal.Runtime'); },
    value => { value[1].version = '0.2.0.0'; },
    value => { value[0].file = 'other.dll'; },
    value => { value[0].informationalVersion = '0.1.0-other+' + 'a'.repeat(40); },
    value => { value[3].buildMode = 'integration-probe'; },
    value => { value[0].moduleId = ''; },
    value => { value[0].moduleId = 'A'.repeat(32); },
    value => { value[0].moduleId = '0'.repeat(32); },
    value => { value[1] = value[0]; },
  ]) { const value = records(); mutate(value); assert.throws(() => validateManagedClosure(value, '0.1.0.0', informationalVersion)); }
  const inspected = { size: 4096, sha256: 'a'.repeat(64) };
  requireInspectedBytes(inspected, { ...inspected });
  assert.throws(() => requireInspectedBytes(inspected, { size: 4096, sha256: 'b'.repeat(64) }), /CORE_INSPECTED_BYTES_CHANGED/);
});

test('托管索引仅从同一已核复制字节派生固定四角色，不复制版本或SHA', () => {
  const images = records();
  const copied = images.map(image => ({ path: `mod/${image.file}`, size: image.size, sha256: image.sha256 }));
  copied.push({ path: 'host/host.cjs', size: 999, sha256: 'c'.repeat(64) });
  const expected = { formatVersion: 1, productId: 'skylineslink', components: [
    { path: 'mod/SkylinesLink.Contracts.dll', moduleId: 'a'.repeat(30) + '01' },
    { path: 'mod/SkylinesLink.Application.dll', moduleId: 'a'.repeat(30) + '02' },
    { path: 'mod/SkylinesLink.Infrastructure.dll', moduleId: 'a'.repeat(30) + '03' },
    { path: 'mod/SkylinesLink.Mod.dll', moduleId: 'a'.repeat(30) + '04' },
  ] };
  assert.deepEqual(managedComponentIndex(images, copied), expected);
  assert.deepEqual(managedComponentIndex([...images].reverse(), [...copied].reverse()), expected);
  for (const [mutate, error] of [
    [(_images, files) => { files[0].sha256 = 'd'.repeat(64); }, /CORE_INSPECTED_BYTES_CHANGED/],
    [(_images, files) => { files[0].size++; }, /CORE_INSPECTED_BYTES_CHANGED/],
    [(assemblies) => { assemblies.pop(); }, /CORE_MANAGED_SET/],
    [(assemblies) => { assemblies[1] = assemblies[0]; }, /CORE_MANAGED_SET/],
    [(assemblies) => { assemblies[0].name = 'Another.Module'; }, /CORE_MANAGED_IDENTITY/],
    [(assemblies) => { assemblies[0].file = 'other.dll'; }, /CORE_MANAGED_IDENTITY/],
    [(assemblies) => { assemblies[0].moduleId = ''; }, /CORE_MANAGED_IDENTITY/],
    [(assemblies) => { assemblies[0].moduleId = 'A'.repeat(32); }, /CORE_MANAGED_IDENTITY/],
    [(assemblies) => { assemblies[0].moduleId = '0'.repeat(32); }, /CORE_MANAGED_IDENTITY/],
    [(_images, files) => { files.shift(); }, /CORE_MANAGED_IDENTITY/],
    [(_images, files) => { files.push({ ...files[0] }); }, /CORE_COPY_PATHS/],
  ]) {
    const changedImages = structuredClone(images), changedFiles = structuredClone(copied);
    mutate(changedImages, changedFiles);
    assert.throws(() => managedComponentIndex(changedImages, changedFiles), error);
  }
});

test('构建根白名单允许官方多平台输出，但禁止私有/游戏DLL混入', () => {
  validateOutputInventory('mod', [...managedNames.map(name => `${name}.dll`), 'SkylinesLink.Mod_win_x86_64.dll', 'SkylinesLink.Mod_linux_x86_64.so', 'SkylinesLink.Mod_mac_x86_64.bundle']);
  for (const name of ['Game.dll', 'Newtonsoft.Json.dll', 'authorization.json', 'MenuProbeSession.dll']) assert.throws(() => validateOutputInventory('mod', [name]));
  assert.throws(() => validateOutputInventory('Launcher', ['SkylinesLink.Setup.exe']));
  validateOutputInventory('Launcher', ['SkylinesLink.Launcher.exe', 'SkylinesLink.Launcher.pdb', 'SkylinesLink.Deployment.pdb']);
  assert.throws(() => validateOutputInventory('Launcher', ['ThirdParty.Private.pdb']));
  assert.throws(() => validateOutputInventory('host', ['host.cjs.map']));
  assert.throws(() => validateOutputInventory('host', ['host.mjs']));
});

test('源码输入排除链接与私有二进制，只接收明确品牌源素材', () => {
  for (const path of ['LICENSE', 'NuGet.Config', 'src/host/licenses/zod-4.6.7.LICENSE.txt', '.gitattributes', 'src/example.cs', 'assets/branding/mark.svg', 'assets/branding/city-link-concept.png', 'assets/branding/app-icon-256.png']) validateSourcePath(path, '100644');
  for (const [path, mode] of [['src/link.cs', '120000'], ['artifacts/private.json', '100644'], ['.local/state.md', '100644'], ['Game.dll', '100644'], ['screenshot.png', '100644'], ['assets/branding/screenshot.png', '100644'], ['assets/branding/private.svg', '100644'], ['assets/elsewhere/mark.svg', '100644'], ['../bad.cs', '100644']]) assert.throws(() => validateSourcePath(path, mode));
  for (const path of ['openspec/config.yaml', 'AGENTS.md', '.agents/state.json', '.dsh/settings.json',
    'docs/research/history.md', 'docs/requirements/draft.md', 'docs/development/foundation-validation.md'])
    assert.throws(() => validateSourcePath(path, '100644'), { message: 'CORE_PRIVATE_SOURCE' });
  for (const encoding of ['utf8', 'utf16le']) assert.throws(() => rejectPrivatePrefixes(Buffer.from('prefix C:\\Users\\SyntheticProbe\\work', encoding), ['C:\\Users\\SyntheticProbe']));
  rejectPrivatePrefixes(Buffer.from('/_/virtual-source.cs'), ['C:\\Users\\SyntheticProbe']);
});

test('编译输入字节与 Git blob 一致，拒绝仅换行不同的对应内容', async () => {
  const path = resolve(root, 'package.json');
  const bytes = readFileSync(path);
  const text = bytes.toString('utf8');
  const other = Buffer.from(text.includes('\r\n') ? text.replaceAll('\r\n', '\n') : text.replaceAll('\n', '\r\n'));
  const blob = data => createHash('sha1').update(`blob ${data.length}\0`).update(data).digest('hex');
  assert.notDeepEqual(other, bytes);
  await fingerprint(path, [], blob(bytes));
  await assert.rejects(fingerprint(path, [], blob(other)), /CORE_SOURCE_WORKTREE_BYTES/);
});

test('真实git archive的成员与准确HEAD相同；损坏ZIP不当对应源码', () => {
  const archive = spawnSync('git', ['archive', '--format=zip', 'HEAD'], { cwd: root, windowsHide: true, maxBuffer: 64 * 1024 * 1024 });
  assert.equal(archive.status, 0);
  const expected = spawnSync('git', ['ls-tree', '-r', '--name-only', '-z', 'HEAD'], { cwd: root, windowsHide: true, encoding: 'utf8' });
  assert.equal(expected.status, 0);
  assert.deepEqual(archiveFiles(archive.stdout), expected.stdout.split('\0').filter(Boolean).sort());
  const tree = spawnSync('git', ['ls-tree', '-r', '-z', 'HEAD'], { cwd: root, windowsHide: true, encoding: 'utf8' });
  assert.equal(tree.status, 0);
  const blobs = new Map(tree.stdout.split('\0').filter(Boolean).map(entry => { const match = /^\d+ blob ([0-9a-f]{40})\t([\s\S]+)$/.exec(entry); assert.ok(match); return [match[2], match[1]]; }));
  const pkg = spawnSync('git', ['show', 'HEAD:package.json'], { cwd: root, windowsHide: true });
  assert.equal(pkg.status, 0);
  const inspected = new Set();
  assert.deepEqual(archiveFiles(archive.stdout, blobs, (path, bytes) => {
    inspected.add(path);
    if (path === 'package.json') assert.deepEqual(bytes, pkg.stdout);
  }), [...blobs.keys()].sort());
  assert.deepEqual([...inspected].sort(), [...blobs.keys()].sort());
  // Central-directory members remain identical, but this different expected blob must fail.
  const changed = new Map(blobs); changed.set([...changed.keys()][0], '0'.repeat(40));
  assert.throws(() => archiveFiles(archive.stdout, changed, () => assert.fail('Unverified blob inspected')), /CORE_SOURCE_ARCHIVE_CONTENT/);
  assert.throws(() => archiveFiles(archive.stdout.subarray(0, archive.stdout.length - 50)));
  assert.throws(() => archiveFiles(Buffer.alloc(8)));
});
