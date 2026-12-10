// Written by scripts/api-types.mjs from doc/api/client-openapi-v1.json. Do not change it by hand.

export interface ActionAnswer {
  /** As in SituationAnswer. */
  revision: number;
  /** As in SituationAnswer. */
  current: null | CallAnswer;
  /** The call the request was about, also if it is over. */
  call: null | CallAnswer;
}

export interface CallAnswer {
  /** Of the call, not of the meeting. */
  id: string;
  /** Grows with every state. Data with a lower version is out of date. */
  version: number;
  /** Audio or video. */
  type: CallType;
  /** Of the own user. */
  role: CallRole;
  /** See the rules of calls. */
  state: CallState;
  /** The other person. */
  otherUser: OtherUser;
  /** Whole seconds until this state ends by itself; `null` once the call is over. */
  secondsLeft: null | number;
  /** This device started or accepted the call. Only such a device can join. */
  onThisDevice: boolean;
  /** Why the call has the state `failed`. */
  failure: null | CallFailure;
}

export type CallFailure = 'noFreeMeeting' | 'unavailable';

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

export type CallType = 'audio' | 'video';

export interface DeviceAnswer {
  id: string;
  name: string;
}

export interface EnrolRequest {
  code: string;
  deviceName: string;
}

export interface JoinAnswer {
  /** The link to the meeting. Whoever has it can enter the meeting, so it is kept only in memory. */
  url: string;
}

/** It has no revision, because it says nothing about the current call. */
export interface OneCallAnswer {
  call: CallAnswer;
}

export interface OtherUser {
  id: string;
  displayName: string;
}

/** A user as others may see it. */
export interface Person {
  id: string;
  loginName: string;
  displayName: string;
}

export interface ProblemDetails {
  type?: null | string;
  title?: null | string;
  status?: null | number;
  detail?: null | string;
  instance?: null | string;
}

/** Something else was first. The problem says what is true now, like a success. */
export interface RefusedAnswer {
  /** What was refused. It keeps its meaning; the texts may change. */
  type: string;
  /** For developers. */
  title: string;
  /** 409. */
  status: number;
  /** As in ActionAnswer. */
  revision: number;
  /** As in ActionAnswer. */
  current: null | CallAnswer;
  /** As in ActionAnswer. */
  call: null | CallAnswer;
}

export interface SignInAnswer {
  /** This device. */
  device: DeviceAnswer;
  /** The account it is signed in to. */
  user: Person;
  /** Only for programs. A browser gets a cookie that its pages cannot read. */
  token?: null | string;
}

export interface SituationAnswer {
  /** Grows with every change to a call of this user. */
  revision: number;
  /** The call that is not over, if there is one. */
  current: null | CallAnswer;
}

export interface StartRequest {
  /** Chosen by the client; the same when it repeats the request. */
  requestId: string;
  /** Who is called. */
  userId: string;
  /** What the caller has in mind: audio or video. */
  type: CallType;
  /** A forgotten call that shall end first, after asking the user. */
  endCall?: null | string;
}

export interface UsersAnswer {
  users: Person[];
}
