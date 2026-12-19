import { ApiError, problem } from './api';
import { isListOf, isObject } from './contract';
import type { NotificationProviderAnswer as WakeProvider, RegisterRequest } from './generated';

export type { WakeProvider };

const path = '/api/v1/devices/current/notifications';
const answerTimeout = 10_000;

const isProvider = (value: unknown): value is WakeProvider =>
  isObject(value) &&
  typeof value.id === 'string' &&
  isObject(value.options) &&
  Object.values(value.options).every((option) => typeof option === 'string') &&
  typeof value.registered === 'boolean';

const providers = isListOf('providers', isProvider);

/** How the server can wake this browser while no page of Nexus is open. Only for the browser: other
 * programs keep their own connection. */
export class WakeApi {
  readonly #fetch: typeof fetch;

  constructor(fetcher: typeof fetch = (...request) => fetch(...request)) {
    this.#fetch = fetcher;
  }

  /** The providers that the operator has switched on. Servers before 0.4.6 have none. */
  async providers(signal?: AbortSignal): Promise<WakeProvider[]> {
    const response = await this.#send('GET', path, undefined, signal);
    if (response.status === 404) {
      return [];
    }
    const body: unknown = await response.json().catch(() => null);
    return providers(body) ? body.providers : [];
  }

  async register(provider: string, registration: unknown, signal?: AbortSignal) {
    const content: RegisterRequest = { registration };
    await this.#send('PUT', `${path}/${encodeURIComponent(provider)}`, content, signal);
  }

  async remove(provider: string, signal?: AbortSignal) {
    await this.#send('DELETE', `${path}/${encodeURIComponent(provider)}`, undefined, signal);
  }

  async #send(method: string, address: string, content: unknown, signal?: AbortSignal) {
    const limit = AbortSignal.any([
      AbortSignal.timeout(answerTimeout),
      ...(signal ? [signal] : []),
    ]);
    const response = await this.#fetch(address, {
      method,
      headers: content === undefined ? {} : { 'Content-Type': 'application/json' },
      body: content === undefined ? null : JSON.stringify(content),
      signal: limit,
      cache: 'no-store',
    }).catch(() => {
      throw new ApiError(0, 'unreachable');
    });
    if (!response.ok && !(method === 'GET' && response.status === 404)) {
      throw await problem(response);
    }
    return response;
  }
}
