import { samplesOf, tones } from './tones';

test.each(Object.entries(tones))('%s can be repeated without a click', (_, tone) => {
  const samples = samplesOf(tone, 8000);
  expect(samples).toHaveLength(tone.period * 8000);
  const loudest = Math.max(...samples.map(Math.abs));
  expect(loudest).toBeCloseTo(tone.volume, 3);
  expect(Math.abs(samples[0] ?? 1)).toBeLessThan(0.001);
  expect(Math.abs(samples.at(-1) ?? 1)).toBeLessThan(0.001);

  // It pauses, and never jumps: that would be heard as a crack.
  const silent = samples.filter((sample) => sample === 0).length;
  expect(silent / samples.length).toBeGreaterThan(0.2);
  const notes = tone.notes.every(({ at, lasts }) => at + lasts <= tone.period);
  expect(notes).toBe(true);
});
