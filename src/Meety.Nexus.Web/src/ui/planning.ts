/** A time on this device with its offset, as the server wants it: `2027-01-14T09:30:00+01:00`. */
export function localIso(date: Date) {
  const two = (value: number) => String(value).padStart(2, '0');
  const offset = -date.getTimezoneOffset();
  const sign = offset < 0 ? '-' : '+';
  return (
    `${date.getFullYear()}-${two(date.getMonth() + 1)}-${two(date.getDate())}` +
    `T${two(date.getHours())}:${two(date.getMinutes())}:00` +
    `${sign}${two(Math.floor(Math.abs(offset) / 60))}:${two(Math.abs(offset) % 60)}`
  );
}

/** From the fields of the form: a day and two clock times. An end before the start is on the next day. */
export function planTimes(day: string, from: string, to: string) {
  const [year = 0, month = 0, date = 0] = day.split('-').map(Number);
  if (!year || !month || !date || !/^\d\d:\d\d$/.test(from) || !/^\d\d:\d\d$/.test(to)) {
    return null;
  }
  const at = (time: string, later = 0) => {
    const [hours = 0, minutes = 0] = time.split(':').map(Number);
    return new Date(year, month - 1, date + later, hours, minutes);
  };
  const start = at(from);
  const end = at(to, to <= from ? 1 : 0);
  return { startsAt: localIso(start), endsAt: localIso(end) };
}

/** Addresses separated by commas, semicolons or spaces. */
export const addresses = (text: string) =>
  text
    .split(/[\s,;]+/)
    .map((address) => address.trim())
    .filter(Boolean);

export function periodText(startsAt: string, endsAt: string) {
  const start = new Date(startsAt);
  const end = new Date(endsAt);
  const day = start.toLocaleDateString(undefined, {
    weekday: 'short',
    day: 'numeric',
    month: 'short',
  });
  const clock = (date: Date) => date.toLocaleTimeString(undefined, { timeStyle: 'short' });
  return `${day}, ${clock(start)}–${clock(end)}`;
}
