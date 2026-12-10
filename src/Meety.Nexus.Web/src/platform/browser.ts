import type { Platform } from '../app';

/** Marks the page that waits for a meeting. */
const meetingPage = '#meeting';

export const browser: Platform = {
  deviceName: nameOf(navigator.userAgent),
  isVisible: () => document.visibilityState === 'visible',
  onVisible: (listener) => {
    const changed = () => {
      if (document.visibilityState === 'visible') {
        listener();
      }
    };
    document.addEventListener('visibilitychange', changed);
    return () => document.removeEventListener('visibilitychange', changed);
  },
  becomesMeeting: location.hash === meetingPage,
  openMeetingPage: () => {
    const page = window.open(`/${meetingPage}`, '_blank');
    return () => page?.close();
  },
  enter: (link) => {
    window.opener = null; // Meety gets no hold on Nexus.
    location.replace(link);
  },
  leave: () => {
    window.close();
    location.replace('/'); // For a page that the browser does not let close itself.
  },
};

/** Good enough to tell the own devices apart. The order matters: most browsers also name others. */
export function nameOf(userAgent: string) {
  const first = (names: [RegExp, string][]) =>
    names.find(([pattern]) => pattern.test(userAgent))?.[1];
  const program = first([
    [/Edg/, 'Edge'],
    [/Firefox|FxiOS/, 'Firefox'],
    [/Chrome|CriOS/, 'Chrome'],
    [/Safari/, 'Safari'],
  ]);
  const system = first([
    [/iPhone/, 'iPhone'],
    [/iPad/, 'iPad'],
    [/Android/, 'Android'],
    [/Windows/, 'Windows'],
    [/Mac OS/, 'Mac'],
    [/Linux/, 'Linux'],
  ]);
  return `${program ?? 'Browser'}${system ? ` on ${system}` : ''}`;
}
