import { act, renderHook } from '@testing-library/react';
import type { Person } from '../app';
import { useContactSearch } from './useContactSearch';

const person = (name: string): Person => ({
  id: name,
  loginName: name,
  displayName: name,
  picture: null,
});

/** A search whose answers the test gives, in any order. */
function fakeSearch() {
  const asked: {
    query: string;
    signal: AbortSignal;
    answer: (people: Person[]) => void;
    fail: (error: unknown) => void;
  }[] = [];
  const search = (query: string, signal: AbortSignal) =>
    new Promise<Person[]>((answer, fail) => asked.push({ query, signal, answer, fail }));
  return { search, asked };
}

const typed = (search: ReturnType<typeof fakeSearch>['search'], text = '') =>
  renderHook(({ text }) => useContactSearch(text, search), { initialProps: { text } });
const pause = () => act(() => vi.advanceTimersByTimeAsync(300));

beforeEach(() => vi.useFakeTimers());
afterEach(() => vi.useRealTimers());

test('asks after a pause in typing, and not for one letter', async () => {
  const { search, asked } = fakeSearch();
  const view = typed(search, 'b');
  await pause();
  expect(view.result.current).toEqual({ status: 'off' });
  view.rerender({ text: 'bo' });
  view.rerender({ text: 'bob' });
  await pause();
  expect(asked.map(({ query }) => query)).toEqual(['bob']);
  expect(view.result.current).toEqual({ status: 'searching', query: 'bob', earlier: null });
  await act(async () => asked[0]?.answer([person('bob')]));
  expect(view.result.current).toEqual({ status: 'found', query: 'bob', people: [person('bob')] });
});

test('a late answer to an earlier query is not shown as the answer to the present one', async () => {
  const { search, asked } = fakeSearch();
  const view = typed(search, 'bo');
  await pause();
  view.rerender({ text: 'car' });
  expect(asked[0]?.signal.aborted).toBe(true);
  await pause();
  await act(async () => asked[0]?.answer([person('bob')])); // Too late, and cancelled.
  expect(view.result.current).toEqual({ status: 'searching', query: 'car', earlier: null });
  await act(async () => asked[1]?.answer([person('carla')]));
  expect(view.result.current).toEqual({ status: 'found', query: 'car', people: [person('carla')] });

  view.rerender({ text: 'carl' });
  // The people found for "car" stay, marked as earlier, until "carl" is answered.
  expect(view.result.current).toEqual({
    status: 'searching',
    query: 'carl',
    earlier: [person('carla')],
  });
});

test('a failure belongs to its query, and a shorter text ends the search', async () => {
  const { search, asked } = fakeSearch();
  const view = typed(search, 'bob');
  await pause();
  await act(async () => asked[0]?.fail(new TypeError('network')));
  expect(view.result.current).toMatchObject({ status: 'failed', query: 'bob' });
  view.rerender({ text: 'bobb' });
  expect(view.result.current).toEqual({ status: 'searching', query: 'bobb', earlier: null });
  view.rerender({ text: 'b' });
  expect(view.result.current).toEqual({ status: 'off' });
  expect(asked[1]).toBeUndefined();
});

test('leaving cancels the request', async () => {
  const { search, asked } = fakeSearch();
  const view = typed(search, 'bob');
  await pause();
  view.unmount();
  expect(asked[0]?.signal.aborted).toBe(true);
});
