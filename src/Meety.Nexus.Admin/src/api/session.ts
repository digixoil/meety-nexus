import { Away, Refused, Requests } from './requests';

const warnBefore = 2 * 60_000;
const tellEvery = 60_000;
const retryAfter = 5_000;

export interface SessionState {
  /** `starting`: not known yet whether somebody is signed in. */
  phase: 'starting' | 'signedOut' | 'signedIn';
  name: string;
  /** Why nobody is signed in any more. */
  ended: boolean;
  /** The session ends soon unless somebody does something. */
  endsSoon: boolean;
  /** What does not answer. */
  away: 'nexus' | 'database' | null;
  /** A dangerous change waits for the password. */
  passwordWanted: boolean;
}

const nobody: SessionState = {
  phase: 'signedOut',
  name: '',
  ended: false,
  endsSoon: false,
  away: null,
  passwordWanted: false,
};

const whatIsAway = (error: unknown) =>
  error instanceof Away && error.withoutDatabase ? 'database' : 'nexus';

/** Who is signed in to this page, and until when. As soon as nobody is, the page shows nothing more. */
export class Session {
  readonly requests: Requests;
  #state: SessionState = { ...nobody, phase: 'starting' };
  readonly #listeners = new Set<() => void>();
  #acted = false;
  #told = Date.now();
  #ends = 0;
  #timers: ReturnType<typeof setTimeout>[] = [];
  #password: { resolve: () => void; reject: (reason: Error) => void } | null = null;

  constructor(send: typeof fetch = (...request) => fetch(...request)) {
    this.requests = new Requests({
      fetch: send,
      somebodyActed: () => {
        const acted = this.#acted;
        this.#acted = false;
        if (acted) {
          this.#told = Date.now();
        }
        return acted;
      },
      sessionLasts: (milliseconds) => this.#lasts(milliseconds),
    });
  }

  get state() {
    return this.#state;
  }

  subscribe = (listener: () => void) => {
    this.#listeners.add(listener);
    return () => this.#listeners.delete(listener);
  };

  /** Asks until Nexus answers. */
  async start(signal: AbortSignal) {
    while (!signal.aborted) {
      try {
        this.#signedIn((await this.requests.who(signal)).name);
        return;
      } catch (error) {
        if (signal.aborted) {
          return;
        }
        if (error instanceof Refused) {
          this.#change(nobody);
          return;
        }
        this.#change({ away: whatIsAway(error) });
        await new Promise((resolve) => setTimeout(resolve, retryAfter));
      }
    }
  }

  async signIn(name: string, password: string) {
    this.#signedIn((await this.requests.signIn(name, password)).name);
  }

  async setUp(code: string, password: string) {
    this.#signedIn((await this.requests.setUp(code, password)).name);
  }

  async signOut() {
    await this.run(() => this.requests.signOut());
    this.#end(false);
  }

  /** Every request of a page goes through here. If it needs the password again, it waits for it. */
  async run<T>(work: () => Promise<T>): Promise<T> {
    try {
      const result = await work();
      this.#change({ away: null });
      return result;
    } catch (error) {
      if (error instanceof Away) {
        this.#change({ away: whatIsAway(error) });
      } else if (error instanceof Refused) {
        this.#change({ away: null });
        if (error.kind === 'sign-in-required') {
          this.#end(true);
        } else if (error.kind === 'confirmation-required') {
          await this.#askPassword();
          return this.run(work);
        }
      }
      throw error;
    }
  }

  async givePassword(password: string) {
    await this.run(() => this.requests.confirm(password));
    this.#password?.resolve();
    this.#password = null;
    this.#change({ passwordWanted: false });
  }

  refusePassword() {
    this.#password?.reject(new Refused('cancelled', 'Nothing was changed.'));
    this.#password = null;
    this.#change({ passwordWanted: false });
  }

  /** Somebody has clicked or typed. Nexus learns it with the next request, or with one of its own. */
  acted() {
    this.#acted = true;
    if (
      this.#state.phase === 'signedIn' &&
      (this.#state.endsSoon || Date.now() - this.#told >= tellEvery)
    ) {
      this.#told = Date.now();
      this.run(() => this.requests.who()).catch(() => undefined);
    }
  }

  /** After a sleep, timers come late. */
  look() {
    if (this.#state.phase === 'signedIn' && Date.now() >= this.#ends) {
      this.#end(true);
    }
  }

  #askPassword() {
    this.#password?.reject(new Refused('cancelled', 'Nothing was changed.'));
    return new Promise<void>((resolve, reject) => {
      this.#password = { resolve, reject };
      this.#change({ passwordWanted: true });
    });
  }

  #lasts(milliseconds: number) {
    this.#ends = Date.now() + milliseconds;
    this.#timers.forEach(clearTimeout);
    this.#timers = [
      setTimeout(
        () => this.#change({ endsSoon: this.#state.phase === 'signedIn' }),
        milliseconds - warnBefore,
      ),
      setTimeout(() => this.look(), milliseconds),
    ];
    if (milliseconds > warnBefore) {
      this.#change({ endsSoon: false });
    }
  }

  #signedIn(name: string) {
    this.#change({ ...nobody, phase: 'signedIn', name });
  }

  #end(byItself: boolean) {
    if (this.#state.phase !== 'signedIn') {
      return;
    }
    this.#timers.forEach(clearTimeout);
    this.#password?.reject(new Refused('cancelled', 'Nothing was changed.'));
    this.#password = null;
    this.#change({ ...nobody, ended: byItself });
  }

  #change(part: Partial<SessionState>) {
    const next = { ...this.#state, ...part };
    if (
      Object.entries(next).some(([key, value]) => this.#state[key as keyof SessionState] !== value)
    ) {
      this.#state = next;
      this.#listeners.forEach((listener) => listener());
    }
  }
}
