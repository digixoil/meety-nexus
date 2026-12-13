import { useCallback, useState } from 'react';
import type { Call, Client } from '../app';
import { useAction } from './useAction';

/** What the user can do with a call. */
export type CallAction = Parameters<Client['act']>[1];

/**
 * The commands for the present call. They live as long as the signed-in pages, not as long as the
 * card: the card may move between the details and the corner while a command runs. One command at a
 * time; its problem belongs to the call it was given for.
 */
export function useCallControls(client: Client) {
  const { busy, problem, run } = useAction();
  const [about, setAbout] = useState<string | null>(null);

  const command = useCallback(
    (id: string, work: () => Promise<unknown>) => {
      setAbout(id);
      void run(work); // Inside the click: accepting opens the meeting page.
    },
    [run],
  );

  return {
    busy,
    problemFor: (id: string) => (about === id ? problem : ''),
    act: (id: string, action: CallAction) => command(id, () => client.act(id, action)),
    again: (call: Call) => command(call.id, () => client.call(call.otherUser.id, call.type)),
    close: (id: string) => client.close(id),
    silence: (id: string) => client.silence(id),
  };
}

export type CallControls = ReturnType<typeof useCallControls>;
