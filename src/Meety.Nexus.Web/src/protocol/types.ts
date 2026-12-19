import type { CallAnswer, CallState } from './generated';

export type {
  AccountAnswer as OwnAccount,
  CallFailure,
  CallRole,
  CallState,
  CallType,
  ContactAnswer as Contact,
  DeviceAnswer,
  HistoryAnswer as HistoryPage,
  MeetingAnswer as Meeting,
  MeetingRequest as MeetingOrder,
  OwnCodeAnswer as NewCode,
  OwnDeviceAnswer as OwnDevice,
  PastCallAnswer as PastCall,
  Person,
  SettingsAnswer,
  SignInAnswer,
  StartRequest as StartOrder,
} from './generated';

export type CallAction = 'ringing' | 'accept' | 'decline' | 'cancel' | 'hang-up';

/** What the Client API sends about a call. */
export type CallData = CallAnswer;

/** A call with its deadline on this machine's `performance.now()`, which does not follow changes of
 * the system time. */
export interface Call extends Omit<CallData, 'secondsLeft'> {
  endsAt: number | null;
}

/** What is true now for the user. A higher revision is newer. */
export interface Situation {
  revision: number;
  /** If it is not the one of the known settings, they have to be fetched. */
  settingsVersion: number;
  current: Call | null;
}

export interface ActionResult extends Situation {
  /** The call the action was about, also if it is over. It is not the current state. */
  call: Call | null;
  /** The type of the problem if something else was first. */
  refused: string | null;
}

const final: readonly CallState[] = [
  'busy',
  'unavailable',
  'missed',
  'declined',
  'cancelled',
  'failed',
  'ended',
];

/** A state that a newer server has added counts as still going: the client has nothing to do then. */
export const isOver = (call: { state: CallState }) => final.includes(call.state);
