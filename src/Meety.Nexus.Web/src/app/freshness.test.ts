import { Freshness } from './freshness';

test('a build other than the one of the page shows once a connection comes back', async () => {
  const builds = ['0.4.6-dev+a', '0.4.6-dev+a', '0.4.6-dev+b'];
  let outdated = 0;
  const freshness = new Freshness(
    () => Promise.resolve(builds.shift() ?? ''),
    () => outdated++,
  );
  const signal = new AbortController().signal;
  await freshness.check(signal); // The build that handed out the page.
  await freshness.check(signal); // Reconnected to the same one.
  expect(outdated).toBe(0);
  await freshness.check(signal); // Updated meanwhile; also a new commit of the same version counts.
  expect(outdated).toBe(1);
});

test('a failing question changes nothing and is asked again next time', async () => {
  let fail = true;
  let outdated = 0;
  const freshness = new Freshness(
    () => (fail ? Promise.reject(new Error('away')) : Promise.resolve('1+a')),
    () => outdated++,
  );
  const signal = new AbortController().signal;
  await freshness.check(signal);
  fail = false;
  await freshness.check(signal);
  await freshness.check(signal);
  expect(outdated).toBe(0);
});
