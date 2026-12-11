import { ApiError, type Call, type PastCall, type RingTone } from '../app';

const problems: Record<string, string> = {
  'urn:meety-nexus:history-changed': 'There is a newer call. Look at it first.',
  'urn:meety-nexus:code-not-valid': 'This code is not valid. Ask for a new one.',
  'urn:meety-nexus:invalid-name': 'Choose another name for the device.',
  'urn:meety-nexus:too-many-requests': 'Too many attempts. Wait a minute.',
  'urn:meety-nexus:device-not-found': 'This device is no longer in the list.',
  'urn:meety-nexus:user-not-found': 'This person is no longer here.',
};

export const problemText = (error: unknown) =>
  (error instanceof ApiError && problems[error.type]) || 'Nexus cannot be reached. Try again.';

export const typeText = (call: Call) => (call.type === 'video' ? 'Video call' : 'Audio call');

/** Whoever did not answer calls back. The type stays the same. */
export const againText = (call: Pick<Call, 'role' | 'state'>) =>
  call.role === 'recipient' && !['ended', 'failed'].includes(call.state)
    ? 'Call back'
    : 'Call again';

/** What is going on, or how it ended, for the person who looks at it. */
export function stateText(call: Call) {
  const name = call.otherUser.displayName;
  switch (call.state) {
    case 'connecting':
      return call.role === 'caller' ? 'Connecting…' : 'Incoming call';
    case 'ringing':
      return call.role === 'caller' ? 'Ringing…' : 'Incoming call';
    case 'provisioning':
      return call.onThisDevice ? 'Preparing the meeting…' : 'On another device';
    case 'ready':
      return call.onThisDevice ? 'The meeting is ready' : 'On another device';
    case 'busy':
      return call.role === 'caller' ? `${name} is in a call` : 'Missed call';
    case 'unavailable':
      return call.role === 'caller' ? `${name} cannot be reached` : 'Missed call';
    case 'missed':
      return call.role === 'caller' ? 'No answer' : 'Missed call';
    case 'declined':
      return 'Declined';
    case 'cancelled':
      return 'Cancelled';
    case 'failed':
      return call.failure === 'noFreeMeeting'
        ? 'No free meeting. Try again later.'
        : 'The meeting could not be created';
    case 'ended':
      return 'Call ended';
  }
}

/** One line in the history, without the name. */
export function outcomeText(call: PastCall) {
  const mine = call.role === 'caller';
  switch (call.state) {
    case 'busy':
      return mine ? 'Busy' : 'Missed';
    case 'unavailable':
      return mine ? 'Not reached' : 'Missed';
    case 'missed':
      return mine ? 'No answer' : 'Missed';
    case 'declined':
      return mine ? 'Declined' : 'You declined';
    case 'cancelled':
      return call.missed ? 'Missed' : 'Cancelled';
    case 'failed':
      return 'Failed';
    default:
      return mine ? 'Outgoing' : 'Incoming';
  }
}

export const timeText = (time: string) =>
  new Date(time).toLocaleString(undefined, { dateStyle: 'short', timeStyle: 'short' });

export const toneNames: Record<RingTone, string> = {
  classic: 'Classic',
  chime: 'Chime',
  soft: 'Soft',
};
