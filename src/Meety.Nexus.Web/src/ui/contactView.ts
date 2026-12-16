import type { HistoryState, PastCall } from '../app';

const recentCalls = 3;

/** The last calls with one person, as far as the loaded history tells. */
export interface Recent {
  calls: readonly PastCall[];
  /** The history has not been loaded yet. */
  loading: boolean;
  /** Only missed calls are loaded (History shows missed calls only). */
  missedOnly: boolean;
  /** Older calls are not loaded: an empty list does not mean that there were none. */
  partial: boolean;
}

export function recentWith(history: HistoryState, personId: string): Recent {
  const calls = (history.calls ?? [])
    .filter((past) => past.otherUser?.id === personId)
    .slice(0, recentCalls);
  return {
    calls,
    loading: history.calls === null,
    missedOnly: history.missedOnly,
    partial: history.more || history.missedOnly,
  };
}

export const pictureAddress = (id: string, picture: string | null | undefined) =>
  picture
    ? `/api/v1/users/${encodeURIComponent(id)}/picture/${encodeURIComponent(picture)}`
    : undefined;
