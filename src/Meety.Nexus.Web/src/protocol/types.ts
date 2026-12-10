// What the Client API sends. `secondsLeft` is null once a call is over.

export type CallType = 'audio' | 'video';
export type CallRole = 'caller' | 'recipient';
export type CallState =
  | 'connecting'
  | 'ringing'
  | 'provisioning'
  | 'ready'
  | 'busy'
  | 'unavailable'
  | 'missed'
  | 'declined'
  | 'cancelled'
  | 'failed'
  | 'ended';
/** Why a call has failed. */
export type CallFailure = 'noFreeMeeting' | 'unavailable';
export type CallAction = 'ringing' | 'accept' | 'decline' | 'cancel' | 'hang-up';

export interface CallData {
  id: string;
  version: number;
  type: CallType;
  role: CallRole;
  state: CallState;
  otherUser: { id: string; displayName: string };
  secondsLeft: number | null;
  onThisDevice: boolean;
  failure: CallFailure | null;
}

/** A call with its deadline on this machine's `performance.now()`, which does not follow changes of
 * the system time. */
export interface Call extends Omit<CallData, 'secondsLeft'> {
  endsAt: number | null;
}

/** What is true now for the user. A higher revision is newer. */
export interface Situation {
  revision: number;
  current: Call | null;
}

export interface ActionResult extends Situation {
  /** The call the action was about, also if it is over. It is not the current state. */
  call: Call | null;
  /** The type of the problem if something else was first. */
  refused: string | null;
}

export interface StartOrder {
  /** The same for every repetition of one attempt. */
  requestId: string;
  userId: string;
  type: CallType;
  /** A forgotten call that shall end first, after asking the user. */
  endCall?: string;
}

const open: readonly CallState[] = ['connecting', 'ringing', 'provisioning', 'ready'];

export const isOver = (call: { state: CallState }) => !open.includes(call.state);
