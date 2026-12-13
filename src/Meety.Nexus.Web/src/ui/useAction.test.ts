import { act, renderHook } from '@testing-library/react';
import { useAction } from './useAction';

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
