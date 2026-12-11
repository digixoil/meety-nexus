import type { CallType } from '../protocol';

/** The tones that people can choose. The names are stored in their settings. */
export const ringTones = ['classic', 'chime', 'soft'] as const;
export type RingTone = (typeof ringTones)[number];

export interface Sound {
  /** Whether there can be sound at all. */
  readonly possible: boolean;
  /** Whether it may be played now. Browsers allow it only after somebody has used the page. */
  readonly ready: boolean;
  onReady(listener: () => void): () => void;
  /** Call this directly in a click. */
  unlock(): Promise<void>;
  /** Plays until `signal` ends it, or once. `waiting` is what a caller hears.
   * @returns whether it has begun. */
  play(tone: RingTone | 'waiting', signal: AbortSignal, once?: boolean): Promise<boolean>;
}

/** What the system shows beside all programs. */
export interface Notifications {
  /** `default` means that the person has not decided yet. */
  readonly permission: 'impossible' | NotificationPermission;
  /** The person has decided, here or in another page. */
  onChange(listener: () => void): () => void;
  /** Call this directly in a click. */
  ask(): Promise<void>;
  /** Shows the call until `signal` ends it. A click on it brings this page to the front.
   * @returns whether it is shown. */
  show(call: ShownCall, signal: AbortSignal): Promise<boolean>;
}

export interface ShownCall {
  call: string;
  name: string;
  type: CallType;
  silent: boolean;
}

/** What the client needs from the place it runs in. */
export interface Platform {
  /** A suggestion; the person can change it. */
  readonly deviceName: string;
  /** Whether somebody can see the page. */
  isVisible(): boolean;
  onVisible(listener: () => void): () => void;
  /** The network has returned. */
  onOnline(listener: () => void): () => void;
  /** The computer has slept, and the clock that deadlines follow may have stood still. */
  onWake(listener: () => void): () => void;
  /** Whether this page only waits for a meeting, to become it. */
  readonly becomesMeeting: boolean;
  /** Opens such a page beside this one. Browsers allow it only directly in a click; if one refuses,
   * the link to the meeting remains. Returns what closes the page again. */
  openMeetingPage(): () => void;
  /** Whenever this page is opened with a one-time code in its address, also the first time. */
  onCode(listener: (code: string) => void): () => void;
  /** Removes the code from the address. */
  forgetCode(): void;
  copy(text: string): Promise<void>;
  /** Shows the meeting in place of this page. */
  enter(link: string): void;
  /** Closes this page. */
  leave(): void;
  readonly sound: Sound;
  readonly notifications: Notifications;
  /** Runs `work` while no other page of this browser runs something with the same name. Waits for
   * that until `signal` ends it. */
  alone(name: string, signal: AbortSignal, work: () => Promise<void>): Promise<void>;
  /** Tells the other pages of this browser that the user wants silence for a call. */
  shareSilence(call: string): void;
  onSilence(listener: (call: string) => void): () => void;
}
