const seconds = [1, 2, 4, 8, 10];

/** How long to wait after `failures` failed attempts in a row. After the first loss it is anything up
 * to a second, so that not all clients return at the same moment when the server has restarted. */
export function waitAfter(failures: number, random: () => number = Math.random): number {
  if (failures <= 0) {
    return random() * 1000;
  }
  const base = seconds[Math.min(failures, seconds.length) - 1] ?? 10;
  return base * 1000 * (0.8 + random() * 0.4);
}
