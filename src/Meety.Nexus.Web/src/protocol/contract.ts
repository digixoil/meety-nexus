import type {
  ActionAnswer,
  CallAnswer,
  CallState,
  SettingsAnswer,
  SignInAnswer,
  SituationAnswer,
} from './generated';

/** Checks at run time that answers which change the state of the client have the shape of the
 * published description. Generated types alone check nothing. Fields that this version does not
 * know are welcome: the server may add some. */

const states: readonly CallState[] = [
  'connecting',
  'ringing',
  'provisioning',
  'ready',
  'busy',
  'unavailable',
  'missed',
  'declined',
  'cancelled',
  'failed',
  'ended',
];

export const isObject = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

const isId = (value: unknown) =>
  typeof value === 'string' && value.length > 0 && value.length <= 64;

const isCounter = (value: unknown): value is number =>
  typeof value === 'number' && Number.isSafeInteger(value) && value >= 0;

const isOneOf = (value: unknown, known: readonly unknown[]) => known.includes(value);

export function isIdentity(value: unknown): value is SignInAnswer {
  if (!isObject(value)) {
    return false;
  }
  const { user, device } = value;
  return (
    isObject(user) &&
    isId(user.id) &&
    typeof user.displayName === 'string' &&
    typeof user.loginName === 'string' &&
    isObject(device) &&
    isId(device.id) &&
    typeof device.name === 'string'
  );
}

export function isCall(value: unknown): value is CallAnswer {
  if (!isObject(value)) {
    return false;
  }
  const { otherUser, secondsLeft } = value;
  return (
    isId(value.id) &&
    isCounter(value.version) &&
    isOneOf(value.type, ['audio', 'video']) &&
    isOneOf(value.role, ['caller', 'recipient']) &&
    isOneOf(value.state, states) &&
    typeof value.onThisDevice === 'boolean' &&
    isObject(otherUser) &&
    isId(otherUser.id) &&
    typeof otherUser.displayName === 'string' &&
    (secondsLeft === null || isCounter(secondsLeft)) &&
    // Kinds that a newer server adds count as "other": the client shows no reason for them.
    (value.failure === null || typeof value.failure === 'string') &&
    (value.endReason === null || typeof value.endReason === 'string')
  );
}

export function isSituation(value: unknown): value is SituationAnswer {
  return (
    isObject(value) &&
    isCounter(value.revision) &&
    isCounter(value.settingsVersion) &&
    (value.current === null || isCall(value.current))
  );
}

export function isAction(value: unknown): value is ActionAnswer {
  return isSituation(value) && isObject(value) && (value.call === null || isCall(value.call));
}

export function isSettings(value: unknown): value is SettingsAnswer {
  return (
    isObject(value) &&
    isCounter(value.version) &&
    isObject(value.settings) &&
    Object.values(value.settings).every((item) => typeof item === 'string')
  );
}
