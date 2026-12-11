import { browser, nameOf } from './browser';

test('opens the page that becomes the meeting, and closes it again', () => {
  const page = { close: vi.fn() };
  const open = vi.spyOn(window, 'open').mockReturnValue(page as unknown as Window);
  const close = browser.openMeetingPage();
  expect(open).toHaveBeenCalledExactlyOnceWith('/#meeting', '_blank');
  close();
  expect(page.close).toHaveBeenCalledOnce();

  open.mockReturnValue(null); // refused
  expect(browser.openMeetingPage()).not.toThrow();
});

test('notices that the computer has slept, whatever the clocks do otherwise', () => {
  vi.useFakeTimers();
  const woken = vi.fn();
  const forget = browser.onWake(woken);
  vi.advanceTimersByTime(600_000);
  vi.setSystemTime(Date.now() - 60_000); // Somebody corrects the time.
  vi.advanceTimersByTime(5_000);
  vi.setSystemTime(Date.now() + 2_000);
  vi.advanceTimersByTime(5_000);
  expect(woken).not.toHaveBeenCalled();
  vi.setSystemTime(Date.now() + 60_000);
  vi.advanceTimersByTime(5_000);
  expect(woken).toHaveBeenCalledOnce();
  forget();
  vi.setSystemTime(Date.now() + 60_000);
  vi.advanceTimersByTime(5_000);
  expect(woken).toHaveBeenCalledOnce();
  vi.useRealTimers();
});

test.each([
  ['Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/148.0.0.0 Safari/537.36', 'Chrome on Windows'],
  ['Mozilla/5.0 (Windows NT 10.0) Chrome/148.0 Safari/537.36 Edg/148.0', 'Edge on Windows'],
  ['Mozilla/5.0 (X11; Linux x86_64; rv:150.0) Gecko/20100101 Firefox/150.0', 'Firefox on Linux'],
  ['Mozilla/5.0 (Linux; Android 16) Chrome/148.0 Mobile Safari/537.36', 'Chrome on Android'],
  [
    'Mozilla/5.0 (iPhone; CPU iPhone OS 26_0 like Mac OS X) Version/26.0 Safari/604.1',
    'Safari on iPhone',
  ],
  ['Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) Version/26.0 Safari/605.1.15', 'Safari on Mac'],
  ['something else', 'Browser'],
])('names %s', (userAgent, name) => {
  expect(nameOf(userAgent)).toBe(name);
});
