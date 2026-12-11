import { createServer, request, type ServerResponse } from 'node:http';
import type { AddressInfo } from 'node:net';

/** A network between a browser and Nexus, as an HTTP proxy. While it is down, nothing arrives in
 * either direction, and nobody is told: connections stay open, but are dead for good. */
export async function network() {
  let down = false;
  const waiting: ServerResponse[] = [];
  const server = createServer((incoming, outgoing) => {
    if (down) {
      waiting.push(outgoing);
      return;
    }
    const onward = request(
      incoming.url ?? '',
      { method: incoming.method, headers: incoming.headers },
      (answer) => {
        if (down) {
          return;
        }
        outgoing.writeHead(answer.statusCode ?? 502, answer.headers);
        let dead = false;
        answer.on('data', (piece) => {
          dead ||= down;
          if (!dead) {
            outgoing.write(piece);
          }
        });
        answer.on('end', () => {
          if (!dead) {
            outgoing.end();
          }
        });
      },
    );
    onward.on('error', () => outgoing.destroy());
    incoming.pipe(onward);
  });
  server.on('connect', (_, socket) => socket.destroy()); // Vite's own connection for developers.
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  return {
    address: `http://127.0.0.1:${(server.address() as AddressInfo).port}`,
    goDown: () => (down = true),
    comeBack: () => (down = false),
    close: () => {
      server.closeAllConnections();
      server.close();
    },
  };
}
