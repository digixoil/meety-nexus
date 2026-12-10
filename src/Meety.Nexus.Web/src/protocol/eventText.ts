export interface ServerEvent {
  name: string;
  data: string;
}

/** Reads the text of an event stream (`text/event-stream`), which can arrive in any pieces. */
export class EventText {
  readonly #decoder = new TextDecoder();
  #rest = '';
  #name = '';
  #data: string[] = [];

  add(bytes: Uint8Array): ServerEvent[] {
    const lines = (this.#rest + this.#decoder.decode(bytes, { stream: true })).split('\n');
    this.#rest = lines.pop() ?? '';
    const events: ServerEvent[] = [];
    for (const raw of lines) {
      const line = raw.endsWith('\r') ? raw.slice(0, -1) : raw;
      if (line === '') {
        if (this.#name !== '') {
          events.push({ name: this.#name, data: this.#data.join('\n') });
        }
        this.#name = '';
        this.#data = [];
        continue;
      }
      const colon = line.indexOf(':');
      const field = colon < 0 ? line : line.slice(0, colon);
      const value = colon < 0 ? '' : line.slice(colon + 1).replace(/^ /, '');
      if (field === 'event') {
        this.#name = value;
      } else if (field === 'data') {
        this.#data.push(value);
      }
    }
    return events;
  }
}
