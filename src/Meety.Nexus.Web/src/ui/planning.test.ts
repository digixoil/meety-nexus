import { ahead, periodText, planProblemText, planTimes, proposal } from './planning';

const env = (globalThis as unknown as { process: { env: Record<string, string | undefined> } })
  .process.env;
let zone: string | undefined;

beforeEach(() => {
  zone = env.TZ;
  env.TZ = 'Europe/Stockholm'; // Node follows a change of TZ at once.
});

afterEach(() => {
  env.TZ = zone;
});

test('ordinary times have their offset', () => {
  expect(planTimes('2027-02-01', '09:30', '10:30')).toEqual({
    startsAt: '2027-02-01T09:30:00+01:00',
    endsAt: '2027-02-01T10:30:00+01:00',
  });
  expect(planTimes('2027-07-01', '09:30', '10:30')).toEqual({
    startsAt: '2027-07-01T09:30:00+02:00',
    endsAt: '2027-07-01T10:30:00+02:00',
  });
});

test('an end before the start is on the next day, and both days are shown', () => {
  const plan = planTimes('2027-02-01', '23:30', '01:00');
  expect(plan).toEqual({
    startsAt: '2027-02-01T23:30:00+01:00',
    endsAt: '2027-02-02T01:00:00+01:00',
  });
  const { startsAt, endsAt } = plan as { startsAt: string; endsAt: string };
  const text = periodText(startsAt, endsAt);
  expect(text).toContain(
    new Date(startsAt).toLocaleDateString(undefined, { day: 'numeric', month: 'short' }),
  );
  expect(text).toContain(
    new Date(endsAt).toLocaleDateString(undefined, { day: 'numeric', month: 'short' }),
  );
});

test('a time that the clock skips or shows twice is refused, not guessed', () => {
  expect(planTimes('2027-03-28', '02:30', '04:00')).toEqual({ problem: 'skipped', time: '02:30' });
  expect(planTimes('2027-10-31', '02:30', '04:00')).toEqual({ problem: 'repeated', time: '02:30' });
  // The end is checked as well.
  expect(planTimes('2027-03-28', '01:00', '02:15')).toEqual({ problem: 'skipped', time: '02:15' });
  expect(planTimes('2027-10-30', '23:00', '02:00')).toEqual({ problem: 'repeated', time: '02:00' });
  // Next to the change, times are fine.
  expect(planTimes('2027-03-28', '03:00', '04:00')).toEqual({
    startsAt: '2027-03-28T03:00:00+02:00',
    endsAt: '2027-03-28T04:00:00+02:00',
  });
  expect(planTimes('2027-10-31', '03:00', '04:00')).toEqual({
    startsAt: '2027-10-31T03:00:00+01:00',
    endsAt: '2027-10-31T04:00:00+01:00',
  });
  expect(planProblemText({ problem: 'skipped', time: '02:30' })).toContain('does not exist');
});

test('unreadable fields give nothing', () => {
  expect(planTimes('', '09:00', '10:00')).toBeNull();
  expect(planTimes('2027-02-01', '9', '10:00')).toBeNull();
});

test('the form proposes the next full hour, for an hour', () => {
  expect(proposal(new Date(2027, 1, 1, 14, 20))).toEqual({
    day: '2027-02-01',
    from: '15:00',
    to: '16:00',
  });
  expect(proposal(new Date(2027, 1, 1, 22, 0))).toEqual({
    day: '2027-02-01',
    from: '23:00',
    to: '00:00',
  });
  expect(proposal(new Date(2027, 1, 28, 23, 10))).toEqual({
    day: '2027-03-01',
    from: '00:00',
    to: '01:00',
  });
  expect(proposal(new Date(2027, 11, 31, 23, 59))).toEqual({
    day: '2028-01-01',
    from: '00:00',
    to: '01:00',
  });
});

test('only times that still lie ahead are kept', () => {
  const now = new Date(2027, 1, 1, 14, 20);
  expect(ahead('2027-02-01', '15:00', '16:00', now)).toBe(true);
  expect(ahead('2027-02-01', '14:00', '15:00', now)).toBe(false);
  expect(ahead('2027-01-31', '15:00', '16:00', now)).toBe(false);
  expect(ahead('', '', '', now)).toBe(false);
});
