import { open } from 'node:fs/promises';
import type { Capability } from '../catalog/catalog.ts';
import { matchTools } from '../catalog/search.ts';
import type { GameClient } from '../game-client/game-client.ts';
import { productVersion } from '../shared/identity.ts';
import { measureJson, parseRawContractJson } from '../shared/json-budget.ts';
import { probeLimits } from '../shared/limits.ts';

function error(code: string, message: string, details?: unknown) {
  return { exitCode: 2, body: { ok: false, error: { code, message, ...(details === undefined ? {} : { details }) } } };
}

async function readArgumentsFile(path: string) {
  const file = await open(path, 'r');
  try {
    const stat = await file.stat();
    const { size } = stat;
    if (!stat.isFile() || size > probeLimits.messageBytes) throw new Error('Only bounded JSON files are supported.');
    const bytes = Buffer.allocUnsafe(size + 1);
    let used = 0;
    while (used < bytes.length) {
      const { bytesRead } = await file.read(bytes, used, bytes.length - used, used);
      if (bytesRead === 0) break;
      used += bytesRead;
    }
    if (used !== size) throw new Error('The argument file changed while reading.');
    return bytes.subarray(0, used);
  } finally { await file.close(); }
}

async function readArgumentsStdin() {
  const bytes = Buffer.allocUnsafe(probeLimits.messageBytes);
  let used = 0;
  for await (const chunk of process.stdin) {
    const part: Buffer = chunk;
    if (part.length > bytes.length - used) throw new Error('Argument input is too large.');
    used += part.copy(bytes, used);
  }
  if (used === 0) throw new Error('Argument input is empty.');
  return bytes.subarray(0, used);
}

const toolsUsage = 'tools [--match TEXT] [--effect read|write]';

function listTools(catalogue: readonly Capability[], options: readonly string[]) {
  let match: string | undefined;
  let effect: 'read' | 'write' | undefined;
  for (let i = 0; i < options.length; i += 2) {
    const option = options[i];
    const value = options[i + 1];
    if (option === '--match' && match === undefined && value?.trim() && !value.startsWith('--')) {
      match = value;
    } else if (option === '--effect' && effect === undefined && (value === 'read' || value === 'write')) {
      effect = value;
    } else {
      return error('CLI_USAGE', 'Use --cli ' + toolsUsage + '.');
    }
  }
  const tools = [...matchTools(catalogue, match, effect)];
  return { exitCode: 0, body: { ok: true, version: productVersion, tools } };
}

export async function runCli(args: readonly string[], openGame: () => Promise<GameClient>, signal: AbortSignal) {
  const [command = 'help', name, inputOption, input] = args;
  if ((command === 'help' || command === '--help') && args.length <= 1) {
    return { exitCode: 0, body: { ok: true, version: productVersion,
      usage: 'SkylinesLink.Launcher.exe --cli [--profile NAME] [--environment NAME] COMMAND',
      defaults: { profile: 'local', environment: 'default' },
      commands: {
        doctor: 'Check the active installation from the fixed Launcher. Returns a shareable JSON report without starting the game or Host.',
        'connection-status': 'Check saved permissions and HTTP configuration for the selected profile without starting the game.',
        'authorize-local-read': 'Set up the first local read-only connection with player approval. This cannot launch or control the game.',
        'authorize-local-control': 'Apply the first local Control connection only after explicit player authorization.',
        'set-local-access read|control|revoke': 'Apply the explicitly approved permissions for the selected profile. Revoke also disables its HTTP access.',
        reconnect: 'Ask the loaded mod to use saved permissions without applying drafts. Verify the actual game and city with system.context.',
        [toolsUsage]: 'List tool names, capability IDs, effects and revisions. Search names and descriptions with --match.',
        'describe TOOL': 'Return the input and output JSON schemas for a tool name or capability ID.',
        'call TOOL [--json OBJECT | --json-file PATH | --json-stdin]': 'Call one tool through the shared Host handler. Arguments default to {}. With --json-stdin, pipe one UTF-8 object and close stdin.',
      },
      examples: ['--cli tools --match saves --effect read', '--cli describe game.launch', '--cli call skylines_context',
        '--cli call saves.continue.get', '--cli describe saves.reopen', '--cli describe game.new'],
      exits: { '0': 'Result returned', '1': 'Tool or launcher error', '2': 'Invalid command or input', '3': 'Host startup failed',
        '4': 'Cleanup incomplete', '74': 'Result delivery failed', '124': 'Deadline expired', '130': 'Interrupted' },
    } };
  }
  const { productCapabilities } = await import('../catalog/catalog.ts');
  if (command === 'tools') return listTools(productCapabilities, args.slice(1));
  const fromStdin = args.length === 3 && inputOption === '--json-stdin';
  const fromArgument = args.length === 4 && input !== undefined && (inputOption === '--json' || inputOption === '--json-file');
  if (!name || (command === 'describe' ? args.length !== 2 :
    command !== 'call' || !(args.length === 2 || fromStdin || fromArgument))) {
    return error('CLI_USAGE', 'Use --cli help to see the commands and arguments.');
  }
  const capability = productCapabilities.find(item => item.toolName === name || item.id === name);
  if (!capability) return error('UNKNOWN_TOOL', 'Use --cli tools to find an available tool.');
  if (command === 'describe') {
    return { exitCode: 0, body: { ok: true, version: productVersion, name: capability.toolName, id: capability.id,
      revision: capability.schemaRevision, effect: capability.effect, description: capability.description,
      inputSchema: capability.inputSchema, outputSchema: capability.outputSchema } };
  }
  let bytes: Buffer;
  if (fromStdin) {
    try { bytes = await readArgumentsStdin(); }
    catch {
      return error('INVALID_ARGUMENT_STDIN',
        `Pipe one UTF-8 JSON object of at most ${probeLimits.messageBytes} bytes and close stdin.`);
    }
  } else if (inputOption === '--json-file') {
    try { bytes = await readArgumentsFile(input!); }
    catch {
      return error('INVALID_ARGUMENT_FILE',
        `Supply a readable, stable file of at most ${probeLimits.messageBytes} bytes using --json-file.`);
    }
  } else {
    bytes = Buffer.from(input ?? '{}', 'utf8');
  }
  let invocation: unknown;
  try { invocation = parseRawContractJson(bytes, probeLimits); }
  catch { return error('INVALID_JSON', 'Supply one bounded UTF-8 JSON object using --json, --json-file or --json-stdin.'); }
  const checked = capability.validateInput(invocation);
  if (!checked.valid) return error('INVALID_ARGUMENTS', 'The input does not match the tool schema.', checked.issues);
  const { createToolHandlers } = await import('../tool-handlers.ts');
  let opened: GameClient | undefined;
  const game = {
    get instanceId() { return opened?.instanceId; },
    async call(...args: Parameters<GameClient['call']>) {
      opened = await openGame();
      return opened.call(...args);
    },
  };
  const handler = createToolHandlers({ game }, (result, isError, tool, limits) => {
    const body = { ok: !isError, tool: tool.toolName, result };
    if (!isError) measureJson(body, limits);
    return { exitCode: isError ? 1 : 0, body };
  })(capability);
  return await handler(invocation as Record<string, unknown>, { mcpReq: { id: 0, signal } });
}
