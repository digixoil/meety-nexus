import { isAction, isCall, isIdentity, isObject, isSettings, isSituation } from './contract';
import type {
  DevicesAnswer,
  DirectoryAnswer,
  EnrolRequest,
  JoinAnswer,
  RenameDeviceRequest,
  SettingsRequest,
  UsersAnswer,
} from './generated';
import type {
  ActionResult,
  Call,
  CallAction,
  CallData,
  Contact,
  HistoryPage,
  NewCode,
  OwnDevice,
  Person,
  SettingsAnswer,
  SignInAnswer,
  Situation,
  StartOrder,
} from './types';

/** An answer that is no success, or no answer at all (`status` 0). */
export class ApiError extends Error {
  readonly status: number;
  readonly type: string;
  /** How long the server wants to be left alone. */
  readonly retryAfter: number;

  constructor(status: number, type: string, retryAfter = 0) {
    super(`${status} ${type}`);
    this.name = 'ApiError';
    this.status = status;
    this.type = type;
    this.retryAfter = retryAfter;
  }

  get signedOut() {
    return this.status === 401;
  }
}

export interface ApiOptions {
  /** Empty for the own address, as in a browser. */
  baseUrl?: string;
  /** For programs. A browser uses its cookie. */
  token?: string;
  fetch?: typeof fetch;
}

const answerTimeout = 10_000;

export class Api {
  readonly #baseUrl: string;
  readonly #token: string | undefined;
  readonly #fetch: typeof fetch;

  constructor(options: ApiOptions = {}) {
    this.#baseUrl = options.baseUrl ?? '';
    this.#token = options.token;
    this.#fetch = options.fetch ?? ((...request) => fetch(...request));
  }

  /** A browser keeps the token in a cookie that this code cannot read. */
  async signIn(code: string, deviceName: string, signal?: AbortSignal): Promise<SignInAnswer> {
    const content: EnrolRequest = { code, deviceName };
    return valid((await this.#json('POST', '/devices', { content, signal })).body, isIdentity);
  }

  /** The version of the server, which also hands out this client. */
  async version(signal?: AbortSignal): Promise<string> {
    const response = await this.#fetch(`${this.#baseUrl}/version`, {
      signal: signal ?? null,
      cache: 'no-store',
    });
    if (!response.ok) {
      throw errorFrom(response);
    }
    return ((await response.json()) as { version: string }).version;
  }

  async me(signal?: AbortSignal): Promise<SignInAnswer> {
    return valid((await this.#json('GET', '/me', { signal })).body, isIdentity);
  }

  /** The devices of the own user, the newest first. */
  async devices(signal?: AbortSignal): Promise<OwnDevice[]> {
    return ((await this.#json('GET', '/devices', { signal })).body as DevicesAnswer).devices;
  }

  async renameDevice(id: string, name: string): Promise<void> {
    const content: RenameDeviceRequest = { name };
    await this.#json('PATCH', `/devices/${encodeURIComponent(id)}`, { content });
  }

  /** Signs out a device of the own user at once. An unused code stops working. */
  async removeDevice(id: string): Promise<void> {
    await this.#json('DELETE', `/devices/${encodeURIComponent(id)}`, {});
  }

  /** Signs out this device. */
  async signOut(): Promise<void> {
    await this.#json('DELETE', '/devices/current', {});
  }

  /** For another device of the own user. An earlier code stops working. */
  async createCode(): Promise<NewCode> {
    return (await this.#json('POST', '/devices/codes', {})).body as NewCode;
  }

  async search(text: string, signal?: AbortSignal): Promise<Person[]> {
    const path = `/users?search=${encodeURIComponent(text)}`;
    return ((await this.#json('GET', path, { signal })).body as UsersAnswer).users;
  }

  /** The personal directory, by name. */
  async directory(signal?: AbortSignal): Promise<Contact[]> {
    return ((await this.#json('GET', '/directory', { signal })).body as DirectoryAnswer).users;
  }

  async addToDirectory(userId: string): Promise<void> {
    await this.#json('PUT', `/directory/${encodeURIComponent(userId)}`, {});
  }

  async removeFromDirectory(userId: string): Promise<void> {
    await this.#json('DELETE', `/directory/${encodeURIComponent(userId)}`, {});
  }

  /** Keys and values that clients keep for the user. Ignore those you do not know. */
  async settings(signal?: AbortSignal): Promise<SettingsAnswer> {
    return valid((await this.#json('GET', '/settings', { signal })).body, isSettings);
  }

  /** Changes only the named ones; `null` removes one. */
  async changeSettings(
    settings: SettingsRequest['settings'],
    signal?: AbortSignal,
  ): Promise<SettingsAnswer> {
    const content: SettingsRequest = { settings };
    return valid((await this.#json('PATCH', '/settings', { content, signal })).body, isSettings);
  }

  async current(signal?: AbortSignal): Promise<Situation> {
    const { body, sentAt } = await this.#json('GET', '/calls/current', { signal });
    const { revision, settingsVersion, current } = valid(body, isSituation);
    return { revision, settingsVersion, current: withDeadline(current, sentAt) };
  }

  async call(id: string, signal?: AbortSignal): Promise<Call> {
    const { body, sentAt } = await this.#json('GET', `/calls/${encodeURIComponent(id)}`, {
      signal,
    });
    const call = valid(isObject(body) ? body.call : undefined, isCall);
    if (call.id !== id) {
      throw invalidAnswer();
    }
    return withDeadline(call, sentAt);
  }

  /** Calls that are over, newest first.
   * @param wanted `before`: only calls older than the one with this ID. */
  async history(
    wanted: { missedOnly?: boolean; before?: string } = {},
    signal?: AbortSignal,
  ): Promise<HistoryPage> {
    const query = new URLSearchParams();
    if (wanted.missedOnly) {
      query.set('missed', 'true');
    }
    if (wanted.before) {
      query.set('before', wanted.before);
    }
    const path = query.size > 0 ? `/calls?${query}` : '/calls';
    return (await this.#json('GET', path, { signal })).body as HistoryPage;
  }

  /** The missed calls are not new any more. Refused if the history is not the seen one. */
  historySeen(revision: number, signal?: AbortSignal): Promise<ActionResult> {
    return this.#action('/calls/seen', { content: { revision }, signal });
  }

  /** For the own user only. Refused if the history is not the seen one. */
  async clearHistory(revision: number, signal?: AbortSignal): Promise<ActionResult> {
    return toResult(await this.#json('DELETE', `/calls?revision=${revision}`, { signal }));
  }

  start(order: StartOrder, signal?: AbortSignal): Promise<ActionResult> {
    return this.#action('/calls', { content: order, signal });
  }

  act(id: string, action: CallAction, signal?: AbortSignal): Promise<ActionResult> {
    return this.#action(`/calls/${encodeURIComponent(id)}/${action}`, { signal });
  }

  /** The link to the meeting, or what is true now if there is none. Whoever has the link can enter
   * the meeting, so keep it only in memory. */
  async join(id: string, signal?: AbortSignal): Promise<string | ActionResult> {
    const answer = await this.#json('POST', `/calls/${encodeURIComponent(id)}/join`, { signal });
    return answer.refused === null ? (answer.body as JoinAnswer).url : toResult(answer);
  }

  /** The stream stays open until `signal` ends it.
   * @param id Random, the same for every attempt of one page: a new stream replaces the earlier one,
   * whose broken connection the server may not have noticed. */
  async events(id: string, signal: AbortSignal): Promise<ReadableStream<Uint8Array>> {
    const response = await this.#send('GET', `/events?stream=${id}`, { signal });
    if (!response.ok || !response.body) {
      throw await problem(response);
    }
    return response.body;
  }

  async #action(
    path: string,
    request: { content?: unknown; signal?: AbortSignal | undefined },
  ): Promise<ActionResult> {
    return toResult(await this.#json('POST', path, request));
  }

  async #json(
    method: string,
    path: string,
    request: { content?: unknown; signal?: AbortSignal | undefined },
  ) {
    const limit = new AbortController();
    const stop = () => limit.abort();
    const timer = setTimeout(stop, answerTimeout);
    request.signal?.addEventListener('abort', stop);
    if (request.signal?.aborted) {
      stop();
    }
    try {
      const sentAt = performance.now();
      const response = await this.#send(method, path, { ...request, signal: limit.signal });
      if (response.ok) {
        const body = response.status === 204 ? null : parse(await response.text());
        return { body, sentAt, refused: null };
      }
      // A refusal of an action also says what is true now.
      const body = (await response.json().catch(() => ({}))) as {
        type?: string;
        revision?: number;
      };
      if (response.status === 409 && body.revision !== undefined) {
        return { body, sentAt, refused: body.type ?? '' };
      }
      throw errorFrom(response, body.type);
    } catch (error) {
      throw error instanceof ApiError ? error : new ApiError(0, 'unreachable');
    } finally {
      clearTimeout(timer);
      request.signal?.removeEventListener('abort', stop);
    }
  }

  #send(
    method: string,
    path: string,
    request: { content?: unknown; signal?: AbortSignal | undefined },
  ) {
    const headers: Record<string, string> = {};
    if (this.#token) {
      headers.Authorization = `Bearer ${this.#token}`;
    }
    if (request.content !== undefined) {
      headers['Content-Type'] = 'application/json';
    }
    return this.#fetch(`${this.#baseUrl}/api/v1${path}`, {
      method,
      headers,
      body: request.content === undefined ? null : JSON.stringify(request.content),
      signal: request.signal ?? null,
      cache: 'no-store',
    });
  }
}

function toResult(answer: { body: unknown; sentAt: number; refused: string | null }): ActionResult {
  const { revision, settingsVersion, current, call } = valid(answer.body, isAction);
  return {
    revision,
    settingsVersion,
    current: withDeadline(current, answer.sentAt),
    call: withDeadline(call, answer.sentAt),
    refused: answer.refused,
  };
}

/** In milliseconds, the longest that `setTimeout` waits. */
const longestTimer = 2_147_483_647;

const invalidAnswer = () => new ApiError(502, 'urn:meety-nexus:invalid-response');

/** The answer has the shape of the description, or it counts as a bad answer of the server. */
function valid<T>(body: unknown, fits: (value: unknown) => value is T): T {
  if (!fits(body)) {
    throw invalidAnswer();
  }
  return body;
}

function parse(text: string): unknown {
  try {
    return JSON.parse(text) as unknown;
  } catch {
    throw invalidAnswer();
  }
}

async function problem(response: Response) {
  const body = (await response.json().catch(() => ({}))) as { type?: string };
  return errorFrom(response, body.type);
}

function errorFrom(response: Response, type = 'unknown') {
  const seconds = Number(response.headers.get('Retry-After') ?? 0);
  return new ApiError(
    response.status,
    type,
    // A longer wait would make the timer fire at once, and the client ask again and again.
    Number.isFinite(seconds) ? Math.min(Math.max(0, seconds) * 1000, longestTimer) : 0,
  );
}

/** Counts from the moment of sending, so that the client is never later than the server. */
function withDeadline(call: CallData, sentAt: number): Call;
function withDeadline(call: CallData | null, sentAt: number): Call | null;
function withDeadline(call: CallData | null, sentAt: number): Call | null {
  if (!call) {
    return null;
  }
  const { secondsLeft, ...rest } = call;
  return { ...rest, endsAt: secondsLeft === null ? null : sentAt + secondsLeft * 1000 };
}
