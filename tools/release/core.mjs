import { constants, createReadStream } from 'node:fs';
import { copyFile, lstat, mkdir, readFile, readdir, realpath, writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { dirname, join, relative, resolve } from 'node:path';
import { inflateRawSync } from 'node:zlib';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { allowsProjectReference, managedProjectPaths } from '../architecture/check.mjs';
import { nodeRuntimeExecutable, verifyNodeRuntime } from './runtime-inputs.mjs';
import { managedNames, managedComponentIndex, meetsMinimumVersion, rejectPrivatePrefixes, requireInspectedBytes, validateManagedClosure, validateOutputInventory, validateSourcePath } from './core-policy.mjs';

const root = resolve(import.meta.dirname, '../..');
const releaseDirectory = join(root, 'artifacts', 'release');
const installerScript = 'tools/release/installer-zip.ps1';
const maximumFile = 256 * 1024 * 1024;
const maximumArchive = 64 * 1024 * 1024;
const requiredSource = [
  'README.md', 'README.zh-CN.md', 'LICENSE', 'package.json', 'pnpm-lock.yaml',
  'global.json', 'SkylinesLink.slnx', 'docs/architecture.md', 'src/host/package.json',
  'src/game/SkylinesLink.Mod/SkylinesLink.Mod.csproj',
  'src/game/SkylinesLink.Application/SkylinesLink.Application.csproj',
  'src/game/SkylinesLink.Infrastructure/SkylinesLink.Infrastructure.csproj',
  'contracts/cs/SkylinesLink.Contracts/SkylinesLink.Contracts.csproj',
];
function run(command, args, capture = true, cwd = root) {
  const result = spawnSync(command, args, { cwd, windowsHide: true, encoding: 'utf8',
    maxBuffer: 4 * 1024 * 1024, stdio: capture ? ['ignore', 'pipe', 'pipe'] : ['ignore', 'inherit', 'inherit'],
    env: { ...process.env, RestoreLockedMode: 'true' } });
  if (result.error || result.status !== 0) throw new Error(result.stderr?.match(/\bCORE_[A-Z_]+\b/)?.[0] ?? 'CORE_COMMAND_FAILED');
  return capture ? result.stdout.trim() : '';
}
function git(...args) { return run('git', args); }
function cleanCommit() {
  if (git('status', '--porcelain=v1', '--untracked-files=all') !== '') throw new Error('CORE_SOURCE_DIRTY');
  if (git('ls-files', '-v', '-z').split('\0').some(record => record && !record.startsWith('H ')))
    throw new Error('CORE_SOURCE_UNCHECKED');
  const commit = git('rev-parse', '--verify', 'HEAD');
  if (!/^[0-9a-f]{40}$/.test(commit)) throw new Error('CORE_SOURCE_COMMIT');
  return commit;
}

function sourceIndex(commit) {
  const blobs = new Map();
  for (const record of git('ls-tree', '-r', '-z', commit).split('\0').filter(Boolean)) {
    const row = /^(\d+) blob ([a-f0-9]{40})\t([\s\S]+)$/.exec(record);
    if (!row) throw new Error('CORE_SOURCE_INDEX');
    const [, mode, blob, path] = row;
    validateSourcePath(path, mode);
    blobs.set(path, blob);
  }
  if (blobs.size > 4096) throw new Error('CORE_SOURCE_BUDGET');
  if (requiredSource.some(path => !blobs.has(path))) throw new Error('CORE_SOURCE_INCOMPLETE');
  return blobs;
}

function verifiedArchive(commit, blobs, privatePrefixes) {
  const result = spawnSync('git', ['archive', '--format=zip', commit], { cwd: root, windowsHide: true, maxBuffer: maximumArchive });
  if (result.error || result.status !== 0) throw new Error('CORE_SOURCE_ARCHIVE');
  const files = archiveFiles(result.stdout, blobs, (path, bytes) => verifySourceBytes(path, bytes, privatePrefixes));
  if (files.length !== blobs.size) throw new Error('CORE_SOURCE_ARCHIVE_SET');
  return { bytes: result.stdout, sha256: createHash('sha256').update(result.stdout).digest('hex') };
}
function verifySourceBytes(path, bytes, privatePrefixes) {
  if (path.endsWith('.png')) return;
  rejectPrivatePrefixes(bytes, privatePrefixes);
  const text = bytes.toString('utf8');
  if (path.endsWith('.gitattributes') && /\bexport-(?:ignore|subst)\b/.test(text)) throw new Error('CORE_SOURCE_ARCHIVE_ATTRIBUTES');
  if (/(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{40,}|-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----)/.test(text))
    throw new Error('CORE_SOURCE_SENSITIVE_CONTENT');
}

export function verifyOutgoingSource(repository, base, head, privatePrefixes) {
  if (![base, head].every(revision => /^[a-f0-9]{40}$/.test(revision))) throw new Error('CORE_SOURCE_BASE');
  const gitAt = (...args) => run('git', args, true, repository);
  if (gitAt('merge-base', base, head) !== base) throw new Error('CORE_SOURCE_BASE_NOT_ANCESTOR');
  const range = base + '..' + head;
  const revisions = gitAt('rev-list', '--reverse', '--parents', range).split('\n').filter(Boolean);
  const checked = new Set();
  for (const revision of revisions) {
    const [commit, parent] = revision.trim().split(' ');
    // Every newly reachable commit is visited, including merged side branches.
    // A root or a merge is compared with its first parent, so transient files
    // cannot disappear from the review just because the final tree removed them.
    const changes = gitAt('diff-tree', '--root', '-r', '--raw', '--no-abbrev', '--no-renames',
      '--diff-filter=AMT', '--no-commit-id', '-z', ...(parent ? [parent, commit] : [commit])).split('\0');
    for (let offset = 0; offset < changes.length - 1; offset += 2) {
      const entry = /^:\d{6} (\d{6}) [a-f0-9]{40} ([a-f0-9]{40}) [AMT]$/.exec(changes[offset]);
      const path = changes[offset + 1];
      if (!entry || !path) throw new Error('CORE_SOURCE_INDEX');
      const [, mode, blob] = entry;
      validateSourcePath(path, mode);
      if (path.endsWith('.png')) continue;
      const identity = blob + (path.endsWith('.gitattributes') ? ':attributes' : '');
      if (checked.has(identity)) continue;
      const result = spawnSync('git', ['cat-file', 'blob', blob], {
        cwd: repository, windowsHide: true, maxBuffer: maximumFile,
      });
      if (result.error || result.status !== 0) throw new Error('CORE_SOURCE_BLOB');
      verifySourceBytes(path, result.stdout, privatePrefixes);
      checked.add(identity);
    }
  }
  verifySourceBytes('commit-messages', Buffer.from(gitAt('log', '--format=%B', '-z', range)), privatePrefixes);
  return { base, commits: revisions.length, checkedBlobs: checked.size };
}

async function absent(path) {
  try { await lstat(path); throw new Error('CORE_EXISTING_BUILD_OUTPUT'); }
  catch (error) { if (error.code !== 'ENOENT') throw error; }
}
async function ordinary(path, directory = false) {
  const expected = resolve(path);
  for (let item = expected; ; item = dirname(item)) {
    const value = await lstat(item);
    if (value.isSymbolicLink() || (item === expected && !directory ? !value.isFile() : !value.isDirectory())) throw new Error('CORE_REPARSE_OR_FILE_KIND');
    if (dirname(item) === item) break;
  }
  if ((await realpath(expected)).toLowerCase() !== expected.toLowerCase()) throw new Error('CORE_REDIRECTED_INPUT');
  const value = await lstat(expected, { bigint: true });
  if (!directory && (value.size < 1n || value.size > BigInt(maximumFile))) throw new Error('CORE_FILE_BUDGET');
  return value;
}
export async function fingerprint(path, privatePrefixes, expectedGitBlob) {
  const before = await ordinary(path);
  const digest = createHash('sha256');
  const gitBlob = expectedGitBlob === undefined ? null : createHash('sha1').update(`blob ${before.size}\0`);
  let count = 0, tail = Buffer.alloc(0);
  const overlap = Math.max(1, ...privatePrefixes.map(value => value.length * 2 + 4));
  for await (const part of createReadStream(path, { highWaterMark: 65536 })) {
    count += part.length; if (count > maximumFile) throw new Error('CORE_FILE_BUDGET');
    digest.update(part);
    gitBlob?.update(part);
    const joined = Buffer.concat([tail, part]); rejectPrivatePrefixes(joined, privatePrefixes);
    tail = Buffer.from(joined.subarray(Math.max(0, joined.length - overlap)));
  }
  const after = await ordinary(path);
  if (before.dev !== after.dev || before.ino !== after.ino || before.size !== after.size || before.mtimeNs !== after.mtimeNs || BigInt(count) !== after.size) throw new Error('CORE_INPUT_CHANGED');
  if (gitBlob && gitBlob.digest('hex') !== expectedGitBlob) throw new Error('CORE_SOURCE_WORKTREE_BYTES');
  return { size: count, sha256: digest.digest('hex') };
}
async function inventory(path, kind) {
  await ordinary(path, true);
  const entries = await readdir(path, { withFileTypes: true });
  if (entries.some(entry => !entry.isFile())) throw new Error('CORE_UNEXPECTED_BUILD_OUTPUT');
  validateOutputInventory(kind, entries.map(entry => entry.name));
}

// Git ZIP is generated here, not accepted from outside. Check its exact file set so
// local export-ignore/substitution cannot silently remove matching source material.
export function archiveFiles(bytes, expectedBlobs, inspectBlob) {
  if (bytes.length > maximumArchive) throw new Error('CORE_SOURCE_ARCHIVE_BUDGET');
  let end = bytes.length - 22;
  while (end >= Math.max(0, bytes.length - 65557) && bytes.readUInt32LE(end) !== 0x06054b50) end--;
  if (end < 0 || end < bytes.length - 65557 || bytes.readUInt16LE(end + 4) !== 0 || bytes.readUInt16LE(end + 6) !== 0) throw new Error('CORE_SOURCE_ARCHIVE');
  const count = bytes.readUInt16LE(end + 10), length = bytes.readUInt32LE(end + 12), offset = bytes.readUInt32LE(end + 16);
  if (count < 1 || count > 4096 || count !== bytes.readUInt16LE(end + 8) || offset + length !== end) throw new Error('CORE_SOURCE_ARCHIVE');
  const files = []; let expanded = 0;
  let cursor = offset;
  for (let i = 0; i < count; i++) {
    if (cursor + 46 > end || bytes.readUInt32LE(cursor) !== 0x02014b50) throw new Error('CORE_SOURCE_ARCHIVE');
    const size = bytes.readUInt16LE(cursor + 28), extra = bytes.readUInt16LE(cursor + 30), comment = bytes.readUInt16LE(cursor + 32);
    if (cursor + 46 + size + extra + comment > end) throw new Error('CORE_SOURCE_ARCHIVE');
    const name = new TextDecoder('utf-8', { fatal: true }).decode(bytes.subarray(cursor + 46, cursor + 46 + size));
    if (!name.endsWith('/')) {
      files.push(name);
      if (expectedBlobs) {
        const compressed = bytes.readUInt32LE(cursor + 20), uncompressed = bytes.readUInt32LE(cursor + 24), local = bytes.readUInt32LE(cursor + 42);
        const method = bytes.readUInt16LE(cursor + 10);
        expanded += uncompressed;
        if (!expectedBlobs.has(name) || uncompressed > 8 * 1024 * 1024 || expanded > 64 * 1024 * 1024 || local + 30 > offset
          || bytes.readUInt32LE(local) !== 0x04034b50 || (bytes.readUInt16LE(cursor + 8) & 1) !== 0 || ![0, 8].includes(method)) throw new Error('CORE_SOURCE_ARCHIVE_CONTENT');
        const start = local + 30 + bytes.readUInt16LE(local + 26) + bytes.readUInt16LE(local + 28);
        if (start + compressed > offset) throw new Error('CORE_SOURCE_ARCHIVE_CONTENT');
        const data = bytes.subarray(start, start + compressed);
        const plain = method === 0 ? data : inflateRawSync(data, { maxOutputLength: 8 * 1024 * 1024 });
        const blob = createHash('sha1').update(`blob ${plain.length}\0`).update(plain).digest('hex');
        if (plain.length !== uncompressed || blob !== expectedBlobs.get(name)) throw new Error('CORE_SOURCE_ARCHIVE_CONTENT');
        inspectBlob?.(name, plain);
      }
    }
    cursor += 46 + size + extra + comment;
  }
  if (cursor !== end || new Set(files).size !== files.length) throw new Error('CORE_SOURCE_ARCHIVE');
  return files.sort();
}

async function trackedInputs(tracked) {
  const known = new Set(tracked); let visited = 0;
  // pnpm dependencies are governed by the lock/license inputs; official Mod Library
  // is generated state explicitly excluded by the Mod project, not product source.
  async function walk(path) {
    for (const entry of await readdir(join(root, path), { withFileTypes: true })) {
      const child = `${path}/${entry.name}`;
      if (entry.name === 'node_modules' || child === 'src/game/SkylinesLink.Mod/Library') continue;
      if (++visited > 8192 || entry.isSymbolicLink()) throw new Error('CORE_UNTRACKED_INPUT');
      if (entry.isDirectory()) await walk(child);
      else if (/\.(?:cs|csproj|props|targets|resx|ts|mjs|js|json|ps1|template)$/i.test(entry.name) && !known.has(child)) throw new Error('CORE_UNTRACKED_INPUT');
    }
  }
  for (const directory of ['src', 'contracts', 'tools']) await walk(directory);
  const inputs = ['Compile', 'EmbeddedResource', 'AdditionalFiles'];
  const requestedItems = [...inputs, 'ProjectReference'];
  const inputIdentity = createHash('sha256');
  const projectDependencies = {};
  let inputCount = 0;
  for (const project of managedProjectPaths) {
    const evaluated = JSON.parse(run('dotnet', ['msbuild', project, '-nologo', '-p:Configuration=Release',
      '-p:SkylinesLinkIntegrationProbe=false', '-getItem:' + requestedItems.join(',')]));
    for (const kind of requestedItems) {
      const paths = evaluated.Items[kind].map(item => relative(root, item.FullPath).replaceAll('\\', '/')).sort();
      if (paths.some(path => !known.has(path))) throw new Error('CORE_UNTRACKED_COMPILE_INPUT');
      if (kind === 'ProjectReference') {
        if (paths.some(path => !allowsProjectReference(project, path))) throw new Error('CORE_PROJECT_REFERENCE');
        projectDependencies[project] = paths;
      } else {
        inputIdentity.update(JSON.stringify([project, kind, paths]));
        inputCount += paths.length;
      }
    }
  }
  return { inputCount, inputIdentity: inputIdentity.digest('hex'), projectDependencies };
}

async function helpers() {
  const { build } = createRequire(join(root, 'package.json'))('esbuild');
  const result = await build({ stdin: { contents: `export { requireContract, schemaIds } from './contracts/ts/index.ts'; export { productVersion, internalContractVersion } from './src/host/src/shared/identity.ts';`, resolveDir: root },
    bundle: true, platform: 'node', format: 'esm', target: 'node26', write: false, logLevel: 'silent' });
  return import(`data:text/javascript;base64,${Buffer.from(result.outputFiles[0].text).toString('base64')}`);
}

export async function buildCore() {
  if (process.platform !== 'win32') throw new Error('CORE_WINDOWS_REQUIRED');
  const sourceCommit = cleanCommit();
  for (const name of ['host', 'nativeaot', 'dotnet']) await absent(join(root, 'artifacts', name));
  await absent(releaseDirectory);
  await ordinary(root, true);
  const pkg = JSON.parse(await readFile(join(root, 'package.json'), 'utf8'));
  if (!meetsMinimumVersion(process.version, pkg.engines.node)
    || !meetsMinimumVersion(run('pwsh', ['-NoProfile', '-NonInteractive', '-Command', 'pnpm --version']), pkg.engines.pnpm)) throw new Error('CORE_TOOL_VERSION');
  // nvm's stable command may be a managed junction. Resolve only this explicit input;
  // all ordinary source/Core paths keep their strict ancestor/reparse checks.
  const nodeExe = await realpath(nodeRuntimeExecutable());
  await ordinary(nodeExe);
  const node = await verifyNodeRuntime(nodeExe);
  const privatePrefixes = [root, process.env.USERPROFILE ?? ''].filter(Boolean);
  const blobs = sourceIndex(sourceCommit);
  const tracked = [...blobs.keys()].sort();
  let sourceBytes = 0;
  for (const path of tracked) {
    // Empty .gitkeep files are allowed in source; they are not payload files.
    const file = join(root, path); const stat = await lstat(file);
    sourceBytes += stat.size;
    if (stat.size > 8 * 1024 * 1024 || sourceBytes > 64 * 1024 * 1024) throw new Error('CORE_SOURCE_BUDGET');
    if (stat.size === 0 && stat.isFile()) {
      if (blobs.get(path) !== createHash('sha1').update('blob 0\0').digest('hex')) throw new Error('CORE_SOURCE_WORKTREE_BYTES');
      continue;
    }
    await fingerprint(file, privatePrefixes, blobs.get(path));
    if (path.endsWith('.gitattributes') && /\bexport-(?:ignore|subst)\b/.test(await readFile(file, 'utf8'))) throw new Error('CORE_SOURCE_ARCHIVE_ATTRIBUTES');
  }
  if (cleanCommit() !== sourceCommit) throw new Error('CORE_SOURCE_CHANGED');
  const compileInputs = await trackedInputs(tracked);
  // Fresh build roots are mandatory; existing developer caches are never deleted/reused.
  run('pwsh', ['-NoProfile', '-NonInteractive', '-Command', 'pnpm check:generated; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; pnpm typecheck; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; pnpm build:host; exit $LASTEXITCODE'], false);
  run('pwsh', ['-NoProfile', '-NonInteractive', '-File', 'tools/build/publish-desktop.ps1'], false);
  run('pwsh', ['-NoProfile', '-NonInteractive', '-File', 'tools/build/build-mod.ps1', '-Configuration', 'Release'], false);
  if (cleanCommit() !== sourceCommit) throw new Error('CORE_SOURCE_CHANGED');
  if (JSON.stringify(await trackedInputs(tracked)) !== JSON.stringify(compileInputs)) throw new Error('CORE_COMPILE_INPUTS_CHANGED');

  const contract = await helpers();
  if (contract.productVersion !== pkg.version || !/^\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?$/.test(pkg.version)) throw new Error('CORE_PRODUCT_VERSION');
  const mod = join(root, 'artifacts/dotnet/bin/SkylinesLink.Mod/release');
  const host = join(root, 'artifacts/host'), launcher = join(root, 'artifacts/nativeaot/launcher'), setup = join(root, 'artifacts/nativeaot/setup');
  for (const [path, kind] of [[mod, 'mod'], [host, 'host'], [launcher, 'Launcher'], [setup, 'Setup']]) await inventory(path, kind);
  const images = JSON.parse(run('pwsh', ['-NoProfile', '-NonInteractive', '-File', 'tools/release/inspect-core-inputs.ps1', '-ModDirectory', mod, '-LauncherDirectory', launcher, '-SetupDirectory', setup]));
  const informationalVersion = `${pkg.version}+${sourceCommit}`;
  validateManagedClosure(images.assemblies, `${pkg.version.split('-')[0]}.0`, informationalVersion);
  if (images.native.some(image => image.file.endsWith('.exe') && image.informationalVersion !== informationalVersion)) throw new Error('CORE_NATIVE_VERSION');
  const inspected = new Map([...images.assemblies, ...images.native].map(image => [image.file, { size: image.size, sha256: image.sha256 }]));

  const output = releaseDirectory, core = join(output, 'core');
  await mkdir(output); await mkdir(core);
  const sources = [
    ...managedNames.map(name => [join(mod, `${name}.dll`), `mod/${name}.dll`]),
    ...['host.cjs', 'host.cjs.LEGAL.txt', 'host.THIRD_PARTY_NOTICES.txt'].map(name => [join(host, name), `host/${name}`]),
    [nodeExe, 'runtime/node.exe'], [node.license.sourcePath, node.license.relativePath],
    [join(root, 'LICENSE'), 'LICENSE'],
    [join(launcher, 'SkylinesLink.Launcher.exe'), 'desktop/launcher/SkylinesLink.Launcher.exe'],
    [join(setup, 'SkylinesLink.Setup.exe'), 'desktop/setup/SkylinesLink.Setup.exe'],
  ];
  for (const file of ['DOTNET.LICENSE.txt', 'DOTNET.THIRD-PARTY-NOTICES.txt']) {
    const launcherNotice = join(launcher, file);
    const setupNotice = join(setup, file);
    const checkedBytes = await fingerprint(launcherNotice, privatePrefixes);
    requireInspectedBytes(checkedBytes, await fingerprint(setupNotice, privatePrefixes));
    sources.push([launcherNotice, `desktop/${file}`, checkedBytes]);
  }
  const files = [];
  for (const [source, path, inspectedNotice] of sources) {
    const before = await fingerprint(source, privatePrefixes), destination = join(core, path);
    const metadataBytes = inspectedNotice ?? inspected.get(path.split('/').at(-1));
    if (metadataBytes) requireInspectedBytes(metadataBytes, before);
    await mkdir(dirname(destination), { recursive: true }); await ordinary(dirname(destination), true);
    await copyFile(source, destination, constants.COPYFILE_EXCL);
    const copied = await fingerprint(destination, privatePrefixes);
    if (JSON.stringify(before) !== JSON.stringify(copied)) throw new Error('CORE_COPY_CHANGED');
    files.push({ path, ...copied });
  }
  await verifyNodeRuntime(join(core, 'runtime/node.exe'));
  const moduleIndex = managedComponentIndex(images.assemblies, files);
  contract.requireContract(contract.schemaIds.ManagedComponents, moduleIndex);
  const moduleIndexPath = 'mod/managed-components.json';
  await writeFile(join(core, moduleIndexPath), JSON.stringify(moduleIndex) + '\n', { flag: 'wx' });
  files.push({ path: moduleIndexPath, ...await fingerprint(join(core, moduleIndexPath), privatePrefixes) });
  const { sha256: sourceArchiveSha256 } = verifiedArchive(sourceCommit, blobs, privatePrefixes);
  const sourceNotice = `SkylinesLink / 天际互联\n\nProduct version: ${pkg.version}\nSource commit: ${sourceCommit}\nMatching source code is available under MPL-2.0 at either repository. See LICENSE and the third-party notices.\nGitHub: https://github.com/Vodkakakaka/SkylinesLink/tree/${sourceCommit}\nGitee: https://gitee.com/mercurialmemory/skylineslink/tree/${sourceCommit}\n`;
  await writeFile(join(core, 'SOURCE.txt'), sourceNotice, { flag: 'wx' });
  files.push({ path: 'SOURCE.txt', ...await fingerprint(join(core, 'SOURCE.txt'), privatePrefixes) });
  files.sort((a, b) => a.path < b.path ? -1 : a.path > b.path ? 1 : 0);
  const manifest = { productId: 'skylineslink', version: pkg.version, sourceCommit, contractVersion: contract.internalContractVersion, files };
  contract.requireContract(contract.schemaIds.CoreManifest, manifest);
  await writeFile(join(core, 'core-manifest.json'), `${JSON.stringify(manifest, null, 2)}\n`, { flag: 'wx' });
  if (cleanCommit() !== sourceCommit) throw new Error('CORE_SOURCE_CHANGED');
  // This is the existing verified native consumer, not another manifest implementation.
  run(join(core, 'desktop/setup/SkylinesLink.Setup.exe'), ['verify-core', core], false);
  const manifestFact = await fingerprint(join(core, 'core-manifest.json'), privatePrefixes);
  const hostCheck = spawnSync(join(core, 'runtime/node.exe'), [
    join(core, 'host/host.cjs'), '--transport', 'cli', '--profile', 'local',
    '--environment', 'release-check', '--core-manifest-sha256', manifestFact.sha256,
    '--', 'call', 'guidance.get', '--json', '{"guideId":"operation-status","language":"en"}',
  ], { cwd: core, windowsHide: true, encoding: 'utf8', timeout: 10000, maxBuffer: 64 * 1024 });
  if (hostCheck.error || hostCheck.status !== 0) throw new Error('CORE_HOST_STARTUP_FAILED');
  const guide = JSON.parse(hostCheck.stdout);
  if (!guide.ok || guide.result?.sourceKind !== 'productGuide' || guide.result.productVersion !== pkg.version)
    throw new Error('CORE_HOST_GUIDE_UNCONFIRMED');
  const installerName = `SkylinesLink-${pkg.version}-win-x64.zip`;
  const installer = join(output, installerName);
  run('pwsh', ['-NoProfile', '-NonInteractive', '-File', installerScript,
    '-CorePath', core, '-ZipPath', installer, '-ManifestSha256', manifestFact.sha256]);
  const installerFact = await fingerprint(installer, privatePrefixes);
  if (cleanCommit() !== sourceCommit) throw new Error('CORE_SOURCE_CHANGED');
  const report = { kind: 'core-candidate', sourceCommit, sourceTree: git('rev-parse', 'HEAD^{tree}'), version: pkg.version,
    platform: 'win-x64', coreManifestSha256: manifestFact.sha256, payloadFiles: files.length, sourceFiles: tracked.length,
    evaluatedCompileInputs: compileInputs.inputCount, evaluatedCompileInputsSha256: compileInputs.inputIdentity,
    projectDependencies: compileInputs.projectDependencies,
    totalBytes: files.reduce((total, file) => total + file.size, 0), images, setupVerified: true, sourceArchiveSha256,
    marketplaceContent: 'core', installer: { path: installerName, ...installerFact },
    privacyCheck: 'tracked file policy, PE debug-path boundary and local workspace/user-prefix scan only; complete publication review still required',
    gameValidated: false, cleanMachineValidated: false, ordinaryUserValidated: false, marketplaceValidated: false, published: false };
  await writeFile(join(output, 'validation.json'), `${JSON.stringify(report, null, 2)}\n`, { flag: 'wx' });
  return report;
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    const [, , command, ...args] = process.argv;
    if (command === 'verify-source') {
      const [option, base] = args;
      if (args.length !== 0 && (args.length !== 2 || option !== '--since'))
        throw new Error('CORE_COMMAND_REQUIRED');
      const sourceCommit = cleanCommit();
      if (process.env.GITHUB_ACTIONS === 'true' && process.env.GITHUB_SHA !== sourceCommit) throw new Error('CORE_SOURCE_CI_COMMIT');
      const privatePrefixes = [root, process.env.USERPROFILE].filter(Boolean);
      const blobs = sourceIndex(sourceCommit);
      const archive = verifiedArchive(sourceCommit, blobs, privatePrefixes);
      const outgoing = base === undefined ? undefined : verifyOutgoingSource(root, base, sourceCommit, privatePrefixes);
      if (cleanCommit() !== sourceCommit) throw new Error('CORE_SOURCE_CHANGED');
      console.log(JSON.stringify({ kind: 'core-source-verification', sourceCommit, sourceFiles: blobs.size,
        archiveSha256: archive.sha256, outgoing }));
    } else if (command === 'build' && args.length === 0) {
      const result = await buildCore();
      console.log(JSON.stringify({ kind: result.kind, sourceCommit: result.sourceCommit, coreManifestSha256: result.coreManifestSha256,
        payloadFiles: result.payloadFiles, marketplaceContent: result.marketplaceContent, installer: result.installer, published: false }));
    } else if (command === 'verify-package' && args.length === 2) {
      const [zipPath, acceptedHash] = args;
      if (!/^[a-f0-9]{64}$/i.test(acceptedHash)) throw new Error('CORE_CARRIER_INSTALLER_HASH');
      const installer = resolve(zipPath);
      const core = join(dirname(installer), 'core');
      await ordinary(installer);
      await ordinary(core, true);
      console.log(run('pwsh', ['-NoProfile', '-NonInteractive', '-File', installerScript,
        '-CorePath', core, '-ZipPath', installer, '-InstallerSha256', acceptedHash]));
    } else throw new Error('CORE_COMMAND_REQUIRED');
  } catch (error) {
    console.error(JSON.stringify({ kind: 'core-failed', code: /^CORE_[A-Z_]+$/.test(error.message) ? error.message : 'CORE_BUILD_FAILED' }));
    process.exitCode = 1;
  }
}
