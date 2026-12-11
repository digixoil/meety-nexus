import { readFileSync } from 'node:fs';
import { request } from 'node:http';
import { createServer } from 'node:https';
import type { AddressInfo } from 'node:net';

/** Nexus behind HTTPS on this machine, with the certificate that ci/apphost-check.sh has made. */
export async function withHttps(url: string) {
  const pem = readFileSync(process.env.NEXUS_E2E_CERTIFICATE ?? '');
  const target = new URL(url);
  const server = createServer({ key: pem, cert: pem }, (incoming, outgoing) => {
    const headers = { ...incoming.headers, host: target.host };
    if (headers.origin) {
      headers.origin = target.origin; // Nexus knows only this one.
    }
    const { method, url: path } = incoming;
    const onward = request(new URL(path ?? '', target), { method, headers }, (answer) => {
      outgoing.writeHead(answer.statusCode ?? 502, answer.headers);
      answer.pipe(outgoing);
    });
    onward.on('error', () => outgoing.destroy());
    outgoing.on('close', () => onward.destroy());
    incoming.pipe(onward);
  });
  server.on('upgrade', (_, socket) => socket.destroy()); // Vite's own connection for developers.
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  return {
    address: `https://127.0.0.1:${(server.address() as AddressInfo).port}`,
    close: () => {
      server.closeAllConnections();
      server.close();
    },
  };
}
