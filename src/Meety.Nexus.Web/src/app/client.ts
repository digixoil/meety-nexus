import {
  ApiError,
  isOver,
  Session,
  waitAfter,
  type Api,
  type Call,
  type CallAction,
  type CallType,
  type Person,
} from '../protocol';

/** What the client needs from the place it runs in. */
export interface Platform {
  /** A suggestion; the person can change it. */
  readonly deviceName: string;
  /** Whether somebody can see the page. */
  isVisible(): boolean;
  onVisible(listener: () => void): () => void;
  /** Whether this page only waits for a meeting, to become it. */
  readonly becomesMeeting: boolean;
  /** Opens such a page beside this one. Browsers allow it only directly in a click; if one refuses,
   * the link to the meeting remains. Returns what closes the page again. */
  openMeetingPage(): () => void;
  /** Shows the meeting in place of this page. */
  enter(link: string): void;
  /** Closes this page. */
  leave(): void;
}

export interface ClientState {
  account: 'checking' | 'signedOut' | 'signedIn';
  user: Person | null;
  /** Without it the person cannot be called. */
  connected: boolean;
  /** The present call, or the last one until it is closed. */
  call: Call | null;
  /** To the meeting of a call that is ready on this device. It is a secret and stays in memory. */
  link: string | null;
}

const startAttempts = 3;
const longestWaitForCall = 10_000;
const alreadySignedIn = 'urn:meety-nexus:already-signed-in';
const nobody: ClientState = {
  account: 'checking',
  user: null,
  connected: false,
  call: null,
  link: null,
};

/** What a person does with Nexus on this device. It knows neither the page nor its views. */
export class Client {
  readonly #api: Api;
  readonly #platform: Platform;
  readonly #random: () => number;
  readonly #listeners = new Set<() => void>();
  #state = nobody;
  #life = new AbortController();
  #session: Session | null = null;
  /** The call whose link is known or being fetched. */
  #joining: string | null = null;

  constructor(api: Api, platform: Platform, random: () => number = Math.random) {
    this.#api = api;
    this.#platform = platform;
    this.#random = random;
  }

  get deviceName() {
    return this.#platform.deviceName;
  }

  get becomesMeeting() {
    return this.#platform.becomesMeeting;
  }

  getState = () => this.#state;

  subscribe = (listener: () => void) => {
    this.#listeners.add(listener);
    return () => {
      this.#listeners.delete(listener);
    };
  };

  /** Finds out whether this device is signed in. Returns what ends the work again. */
  start = () => {
    this.#life = new AbortController();
    const { signal } = this.#life;
    const forget = this.#platform.onVisible(() => this.#session?.check());
    const waiting = setTimeout(() => {
      if (this.becomesMeeting && !this.#state.call) {
        this.#finish(() => this.#platform.leave());
      }
    }, longestWaitForCall);
    void this.#repeat(signal, async () => {
      try {
        this.#signedIn((await this.#api.me(signal)).user, signal);
      } catch (error) {
        if (!(error instanceof ApiError && error.signedOut)) {
          throw error;
        }
        this.#update({ account: 'signedOut' }, signal);
      }
    });
    return () => {
      this.#life.abort();
      clearTimeout(waiting);
      forget();
      this.#session?.stop();
      this.#session = null;
      this.#joining = null;
      this.#state = nobody;
    };
  };

  signIn = async (code: string, deviceName: string) => {
    const { signal } = this.#life;
    let answer;
    try {
      answer = await this.#api.signIn(code, deviceName, signal);
    } catch (error) {
      if (!(error instanceof ApiError && error.type === alreadySignedIn)) {
        throw error;
      }
      answer = await this.#api.me(signal); // In another tab. The code is still unused.
    }
    this.#signedIn(answer.user, signal);
  };

  search = (text: string, signal?: AbortSignal) => this.#api.search(text, signal);

  /** Call this directly in the click: it also opens the page that becomes the meeting. */
  call = (userId: string, type: CallType) => this.#withMeetingPage(() => this.#call(userId, type));

  /** Like `call`, if the action is to accept. */
  act = (id: string, action: Exclude<CallAction, 'ringing'>) => {
    const work = async () => {
      await this.#session?.act(id, action);
    };
    return action === 'accept' ? this.#withMeetingPage(work) : work();
  };

  async #withMeetingPage(work: () => Promise<void>) {
    const close = this.#platform.openMeetingPage();
    try {
      await work();
    } catch (error) {
      close();
      throw error;
    }
  }

  /** Repeated with the same ID if no answer comes, so there is never a second call. */
  async #call(userId: string, type: CallType) {
    const order = { requestId: crypto.randomUUID(), userId, type };
    for (let attempt = 1; ; attempt++) {
      try {
        await this.#session?.call(order);
        return;
      } catch (error) {
        if (!(error instanceof ApiError && error.status === 0) || attempt === startAttempts) {
          throw error;
        }
        await pause(waitAfter(attempt, this.#random), this.#life.signal);
      }
    }
  }

  /** Removes a call that is over from the screen. */
  close = (id: string) => this.#session?.dismiss(id);

  /** Call this when an incoming call has appeared on the page. As soon as somebody can see it, the
   * server is told that it rings here. Returns what stops this. */
  present = (id: string) => {
    const stop = new AbortController();
    const signal = AbortSignal.any([stop.signal, this.#life.signal]);
    void this.#repeat(signal, async () => {
      await this.#untilVisible(signal);
      if (!signal.aborted) {
        await this.#session?.act(id, 'ringing');
      }
    });
    return () => stop.abort();
  };

  #signedIn(user: Person, signal: AbortSignal) {
    if (signal.aborted) {
      return;
    }
    const session = new Session(this.#api, this.#random);
    this.#session?.stop();
    this.#session = session;
    this.#update({ account: 'signedIn', user }, signal);
    session.subscribe(() => this.#follow(session, signal));
    session.start();
  }

  #follow(session: Session, signal: AbortSignal) {
    if (session !== this.#session || signal.aborted) {
      return;
    }
    const { connection, call } = session.getSnapshot();
    if (connection === 'signedOut') {
      this.#session = null;
      this.#joining = null;
      this.#update({ ...nobody, account: 'signedOut' }, signal);
      return;
    }
    if (this.becomesMeeting && (call ? isElsewhereOrOver(call) : this.#state.call)) {
      this.#finish(() => this.#platform.leave());
      return;
    }
    const joinable = call?.state === 'ready' && call.onThisDevice ? call.id : null;
    const link = joinable === this.#joining ? this.#state.link : null;
    this.#update({ connected: connection === 'connected', call, link }, signal);
    if (joinable !== this.#joining) {
      this.#joining = joinable;
      if (joinable) {
        void this.#fetchLink(joinable, signal);
      }
    }
  }

  /** The page that becomes the meeting does one last thing. What happens to the call while the
   * browser carries it out must not change it. */
  #finish(last: () => void) {
    if (!this.#life.signal.aborted) {
      this.#life.abort();
      this.#session?.stop();
      last();
    }
  }

  #fetchLink(id: string, signal: AbortSignal) {
    return this.#repeat(signal, async () => {
      if (this.#joining !== id) {
        return;
      }
      // If the call has moved on instead, the event stream says so.
      const answer = await this.#api.join(id, signal);
      if (this.#joining === id && typeof answer === 'string') {
        this.#update({ link: answer }, signal);
        if (this.becomesMeeting) {
          this.#finish(() => this.#platform.enter(answer));
        }
      }
    });
  }

  /** Until it succeeds. Only a refusal that another attempt cannot change ends it earlier. */
  async #repeat(signal: AbortSignal, work: () => Promise<void>) {
    for (let failures = 1; !signal.aborted; failures++) {
      try {
        await work();
        return;
      } catch (error) {
        if (!(error instanceof ApiError)) {
          throw error;
        }
        if (error.signedOut || error.status === 404) {
          return;
        }
        await pause(Math.max(waitAfter(failures, this.#random), error.retryAfter), signal);
      }
    }
  }

  #untilVisible(signal: AbortSignal) {
    return new Promise<void>((resolve) => {
      if (this.#platform.isVisible() || signal.aborted) {
        resolve();
        return;
      }
      const done = () => {
        forget();
        signal.removeEventListener('abort', done);
        resolve();
      };
      const forget = this.#platform.onVisible(done);
      signal.addEventListener('abort', done);
    });
  }

  #update(change: Partial<ClientState>, signal: AbortSignal) {
    if (!signal.aborted) {
      this.#state = { ...this.#state, ...change };
      this.#listeners.forEach((listener) => listener());
    }
  }
}

const isElsewhereOrOver = (call: Call) =>
  isOver(call) || (['provisioning', 'ready'].includes(call.state) && !call.onThisDevice);

const pause = (time: number, signal: AbortSignal) =>
  new Promise<void>((resolve) => {
    const done = () => {
      clearTimeout(timer);
      signal.removeEventListener('abort', done);
      resolve();
    };
    const timer = setTimeout(done, time);
    signal.addEventListener('abort', done);
  });
