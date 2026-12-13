export interface ServerEvent {
  name: string;
  data: string;
}

/** Far more than any event of Nexus needs. A longer one ends the stream instead of filling memory. */
const longestEvent = 64 * 1024;

/** Reads the text of an event stream (`text/event-stream`), which can arrive in any pieces. */
export class EventText {
  readonly #decoder = new TextDecoder();
  #rest = '';
  #name = '';
  #data: string[] = [];
  /** Characters of the event that is being read, its lines included. */
  #size = 0;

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
        this.#size = 0;
        continue;
      }
      this.#grow(raw.length + 1);
      const colon = line.indexOf(':');
      const field = colon < 0 ? line : line.slice(0, colon);
      const value = colon < 0 ? '' : line.slice(colon + 1).replace(/^ /, '');
      if (field === 'event') {
        this.#name = value;
      } else if (field === 'data') {
        this.#data.push(value);
      }
    }
    this.#grow(0);
    return events;
  }

  #grow(characters: number) {
    this.#size += characters;
    if (this.#size + this.#rest.length > longestEvent) {
      throw new Error('An event of the stream is too long.');
    }
  }
}
