import { BrowserNotifications } from './notifications';

const created: FakeNotification[] = [];
class FakeNotification {
  static permission: NotificationPermission = 'default';
  static requestPermission = () => {
    FakeNotification.permission = 'granted';
    return Promise.resolve();
  };
  close = vi.fn();
  onshow: () => void = () => undefined;
  onerror: () => void = () => undefined;
  onclick: () => void = () => undefined;
  readonly title: string;
  readonly options: NotificationOptions;

  constructor(title: string, options: NotificationOptions) {
    this.title = title;
    this.options = options;
    created.push(this);
  }
}

afterEach(() => {
  vi.unstubAllGlobals();
  vi.resetModules();
  created.length = 0;
});

const load = async () => {
  vi.stubGlobal('isSecureContext', true);
  vi.stubGlobal('Notification', FakeNotification);
  const module = await import('./notifications');
  return new module.BrowserNotifications();
};

const shown = { call: '1', name: 'Bob', type: 'video', silent: true } as const;

test('not possible without HTTPS', () => {
  expect(new BrowserNotifications().permission).toBe('impossible');
});

test('asks, and tells the page what was decided', async () => {
  const notifications = await load();
  const changed = vi.fn();
  notifications.onChange(changed);
  expect(notifications.permission).toBe('default');
  await notifications.ask();
  expect(notifications.permission).toBe('granted');
  expect(changed).toHaveBeenCalledOnce();
});

test('a program with a window of its own handles the click itself', async () => {
  vi.stubGlobal('isSecureContext', true);
  vi.stubGlobal('Notification', FakeNotification);
  const module = await import('./notifications');
  const onClick = vi.fn();
  const focus = vi.spyOn(window, 'focus').mockReturnValue();
  void new module.BrowserNotifications({ onClick }).show(shown, new AbortController().signal);
  created[0]?.onclick();
  expect(onClick).toHaveBeenCalledOnce();
  expect(focus).not.toHaveBeenCalled();
  expect(created[0]?.close).toHaveBeenCalled();
});

test('shows a call, brings the page to the front on a click, and goes away', async () => {
  const notifications = await load();
  const focus = vi.spyOn(window, 'focus').mockReturnValue();
  const stop = new AbortController();
  const answer = notifications.show(shown, stop.signal);
  const [notification] = created;
  expect(notification).toMatchObject({
    title: 'Bob is calling',
    options: { body: 'Video call', tag: '1', silent: true },
  });
  notification?.onshow();
  expect(await answer).toBe(true);
  notification?.onclick();
  expect(focus).toHaveBeenCalledOnce();
  stop.abort();
  expect(notification?.close).toHaveBeenCalled();
});

test('says when the system does not show it', async () => {
  const notifications = await load();
  const answer = notifications.show(shown, new AbortController().signal);
  created[0]?.onerror();
  expect(await answer).toBe(false);
});
