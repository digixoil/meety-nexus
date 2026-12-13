import { act, renderHook } from '@testing-library/react';
import { useAction, useLatest } from './useAction';

test('starts the work inside the call, ignores a second one while busy, and keeps the problem', async () => {
  const { result } = renderHook(() => useAction());
  let finish: (value: unknown) => void = () => undefined;
  let fail: (error: unknown) => void = () => undefined;
  const work = vi.fn(
    () =>
      new Promise((resolve, reject) => {
        finish = resolve;
        fail = reject;
      }),
  );

  let first: Promise<void> | undefined;
  act(() => {
    first = result.current.run(work);
    expect(work).toHaveBeenCalledOnce(); // Synchronously: a click may open windows.
    void result.current.run(work);
  });
  expect(work).toHaveBeenCalledOnce();
  expect(result.current.busy).toBe(true);
  await act(async () => {
    finish(undefined);
    await first;
  });
  expect(result.current.busy).toBe(false);

  let second: Promise<void> | undefined;
  act(() => {
    second = result.current.run(work);
  });
  await act(async () => {
    fail(new TypeError('Failed to fetch'));
    await second;
  });
  expect(result.current.problem).not.toBe('');
  expect(result.current.busy).toBe(false);
});

test('the last change counts: a late failure of an earlier one shows no problem', async () => {
  const { result } = renderHook(() => useLatest());
  const pending: { resolve: () => void; reject: (error: unknown) => void }[] = [];
  const work = () =>
    new Promise<void>((resolve, reject) => {
      pending.push({ resolve, reject });
    });
  let first: Promise<void> | undefined;
  let second: Promise<void> | undefined;
  act(() => {
    first = result.current.run(work);
    second = result.current.run(work);
  });
  expect(pending).toHaveLength(2); // Both run.
  await act(async () => {
    pending[1]?.resolve();
    await second;
    pending[0]?.reject(new TypeError('Failed to fetch'));
    await first;
  });
  expect(result.current.problem).toBe('');

  let third: Promise<void> | undefined;
  act(() => {
    third = result.current.run(work);
  });
  await act(async () => {
    pending[2]?.reject(new TypeError('Failed to fetch'));
    await third;
  });
  expect(result.current.problem).not.toBe('');
});
