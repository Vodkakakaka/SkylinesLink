import { createHmac, randomBytes } from 'node:crypto';
import { get } from 'node:http';
import { equalProof } from '../../game-client/auth-proof.ts';

export const quitDrainMs = 15_000;
export const drainHeader = 'skylineslink-drain';

export interface HttpDrainIdentity {
  environmentId: string;
  profileId: string;
  profileInstanceId: string;
  grantEpoch: number;
  coreManifestSha256: string;
  authorityEpoch: number;
}

function sign(token: string, identity: HttpDrainIdentity, role: 'probe' | 'draining', port: number, nonce: string, epoch: number) {
  return createHmac('sha256', token).update(JSON.stringify(['SkylinesLink/http-drain/v1', role, identity.environmentId,
    identity.coreManifestSha256, identity.profileId, identity.profileInstanceId, identity.grantEpoch, port, nonce, epoch])).digest('hex');
}

export function replyToDrainProbe(request: string | string[], token: string, identity: HttpDrainIdentity, port: number): string | undefined {
  if (typeof request !== 'string') return;
  const parts = /^(\d{1,16})\.([0-9a-f]{64})\.([0-9a-f]{64})$/.exec(request);
  if (!parts) return;
  const candidateEpoch = Number(parts[1]), nonce = parts[2]!;
  if (!Number.isSafeInteger(candidateEpoch) || candidateEpoch <= identity.authorityEpoch
    || !equalProof(parts[3]!, sign(token, identity, 'probe', port, nonce, candidateEpoch))) return;
  return `${identity.authorityEpoch}.${sign(token, identity, 'draining', port, nonce, identity.authorityEpoch)}`;
}

/** A successful proof keeps the ordinary HTTP socket as the old listener's close signal. */
export async function waitForHttpDrain(port: number, token: string, identity: HttpDrainIdentity, signal: AbortSignal): Promise<boolean> {
  const nonce = randomBytes(32).toString('hex');
  const proof = sign(token, identity, 'probe', port, nonce, identity.authorityEpoch);
  const request = get({ hostname: '127.0.0.1', port, path: '/mcp', agent: false, maxHeaderSize: 1024,
    signal: AbortSignal.any([signal, AbortSignal.timeout(quitDrainMs)]),
    headers: { [drainHeader]: `${identity.authorityEpoch}.${nonce}.${proof}` } });
  let confirmed = false;
  const proofTimer = setTimeout(() => { request.destroy(); }, 750);
  request.on('error', () => {}); // actual close settles the bounded probe, including abort
  request.on('response', response => {
    response.on('error', () => {});
    const header = response.headers[drainHeader];
    const parts = typeof header === 'string' ? /^(\d{1,16})\.([0-9a-f]{64})$/.exec(header) : null;
    if (response.statusCode !== 200 || !parts) { request.destroy(); return; }
    const epoch = Number(parts[1]);
    if (!Number.isSafeInteger(epoch) || epoch < 1 || epoch >= identity.authorityEpoch
      || !equalProof(parts[2]!, sign(token, identity, 'draining', port, nonce, epoch))) { request.destroy(); return; }
    confirmed = true;
    clearTimeout(proofTimer);
    response.once('data', () => { request.destroy(); });
    response.resume();
  });
  await new Promise<void>(resolve => request.once('close', resolve));
  clearTimeout(proofTimer);
  signal.throwIfAborted();
  return confirmed;
}
