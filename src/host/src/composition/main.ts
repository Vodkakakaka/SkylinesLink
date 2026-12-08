import type { DiscoveredGameClient, DiscoveredGameDependencies } from '../game-client/discovered-game-client.ts';
import { GameClientError } from '../game-client/game-client.ts';
import { parseHostOptions } from './options.ts';
import type { StdioRelay } from './stdio-relay.ts';

async function main() {
  let options: ReturnType<typeof parseHostOptions>;
  try { options = parseHostOptions(process.argv.slice(2)); }
  catch { process.exitCode = 2; return; }
  let relay: StdioRelay | undefined;
  let game: DiscoveredGameClient | undefined;
  let host: { closed: Promise<void>; close(): Promise<void> } | undefined;
  let authorizationWatch: Awaited<ReturnType<typeof import('../game-client/discovery.ts').watchHttpAuthorization>> | undefined;
  const stopped = new AbortController();
  const stop = () => {
    stopped.abort();
    void (host?.close() ?? game?.close() ?? relay?.close())?.catch(() => { process.exitCode = 4; });
  };
  process.once('SIGINT', stop);
  process.once('SIGTERM', stop);
  try {
    if (options.transport === 'stdio') {
      const { connectStdioRelay } = await import('./stdio-relay.ts');
      relay = await connectStdioRelay(options.stdioRelay, 5000, stopped.signal);
    }
    const nativeEntry = options.historyReader;
    const selection = { ...options, userProfile: process.env.USERPROFILE ?? '' };
    const launchPipe = process.env.SKYLINESLINK_LAUNCH_PIPE;
    async function openGame(httpGrant?: DiscoveredGameDependencies['httpGrant']) {
      const { DiscoveredGameClient } = await import('../game-client/discovered-game-client.ts');
      const dependencies: DiscoveredGameDependencies = {};
      if (nativeEntry) {
        const { NativeHistoryReader } = await import('../game-client/history-reader.ts');
        const { startExitProcessWatch } = await import('../game-client/exit-process-watch.ts');
        dependencies.historyReader = new NativeHistoryReader(nativeEntry);
        dependencies.observeExit = processId => startExitProcessWatch(nativeEntry, processId);
      }
      if (launchPipe) {
        const { GameLaunchClient } = await import('../game-client/game-launch-client.ts');
        dependencies.launch = new GameLaunchClient(launchPipe, selection);
      }
      if (httpGrant) dependencies.httpGrant = httpGrant;
      stopped.signal.throwIfAborted();
      const opened = new DiscoveredGameClient(selection, dependencies);
      game = opened;
      return opened;
    }
    if (options.transport === 'cli') {
      const { runCli } = await import('./cli.ts');
      const result = await runCli(options.command, openGame, stopped.signal);
      let cleanupIncomplete = false;
      try { await game?.close(); } catch { cleanupIncomplete = true; }
      const body = cleanupIncomplete ? { ...result.body, cleanupIncomplete } : result.body;
      await new Promise<void>((resolve, reject) => {
        process.stdout.write(JSON.stringify(body) + '\n', error => error ? reject(error) : resolve());
      });
      process.exitCode = cleanupIncomplete ? 4 : result.exitCode;
      return;
    }
    if (options.transport === 'http') {
      const { discoverHttpConnection, watchHttpAuthorization } = await import('../game-client/discovery.ts');
      const http = await discoverHttpConnection(selection);
      const { connection, authorization } = http;
      const linkedGame = await openGame({ ...http.handoff, externalHttpToken: authorization.token });
      let verifiedLive = false;
      if (connection) {
        try { await linkedGame.open(connection, stopped.signal); verifiedLive = true; }
        catch (error) {
          if (!(error instanceof GameClientError) || error.code !== 'GAME_ENDPOINT_MISSING') throw error;
        }
      }
      authorizationWatch = await watchHttpAuthorization(selection, http.handoff, authorization.token);
      const handoff = { ...http.handoff, get authorityEpoch() { return linkedGame.subject?.authorityEpoch ?? http.handoff.authorityEpoch; } };
      const signal = AbortSignal.any([authorizationWatch.signal, stopped.signal]);
      const { startHttpHost } = await import('../mcp/transports/http.ts');
      const { waitForHttpDrain } = await import('../mcp/transports/http-handoff.ts');
      const listen = { game: linkedGame, authorization, port: options.port, handoff, authorizationSignal: signal };
      try { host = await startHttpHost(listen); }
      catch (error) {
        if ((error as NodeJS.ErrnoException)?.code !== 'EADDRINUSE' || !verifiedLive) throw error;
        const gameEnded = new AbortController();
        const unsubscribe = linkedGame.onGameClosing(() => gameEnded.abort(new GameClientError('GAME_UNAVAILABLE', '等待端口期间游戏连接已关闭。')));
        try {
          if (!await waitForHttpDrain(options.port, authorization.token, handoff, AbortSignal.any([signal, gameEnded.signal]))) throw error;
        } finally { unsubscribe(); }
        try { host = await startHttpHost(listen); }
        catch (retry) {
          if ((retry as NodeJS.ErrnoException)?.code === 'EADDRINUSE')
            throw new GameClientError('HTTP_DRAIN_PORT_BUSY', '旧 HTTP 已进入收尾，指定端口仍不可用。');
          throw retry;
        }
      }
    } else {
      const { startStdioHost } = await import('../mcp/transports/stdio.ts');
      host = startStdioHost({ game: await openGame() }, relay!.input, relay!.output);
    }
    if (stopped.signal.aborted) await host.close();
    await host.closed;
  } catch (error) {
    if (host) process.exitCode = 4;
    else if (!stopped.signal.aborted) {
      const code = error instanceof GameClientError ? error.code : (error as NodeJS.ErrnoException)?.code;
      process.exitCode = options.transport !== 'http' ? 3
        : code === 'EADDRINUSE' ? 5 : code === 'HTTP_NOT_CONFIGURED' || code === 'HTTP_AUTHORIZATION_CHANGED' || code === 'CONNECTION_NOT_CONFIGURED' ? 6
        : code === 'EACCES' ? 7 : code === 'HTTP_DRAIN_PORT_BUSY' ? 8 : 3;
    }
    const cleaned = await Promise.allSettled([game?.close(), relay?.close()]);
    if (cleaned.some(result => result.status === 'rejected')) process.exitCode = 4;
  } finally {
    await authorizationWatch?.close();
    process.off('SIGINT', stop); process.off('SIGTERM', stop);
  }
}

// Server modes leave standard streams to the Launcher relay. CLI writes one result to stdout.
void main().catch(() => { process.exitCode = 4; });
