import { useState } from 'react';
import type { Client } from '../app';
import { useAction } from './useAction';

/** A code from the address is filled in, but not used before the person says so. */
export function SignIn({ client, offeredCode }: { client: Client; offeredCode: string | null }) {
  const [code, setCode] = useState(offeredCode ?? '');
  const [device, setDevice] = useState(client.deviceName);
  const { busy, problem, run } = useAction();

  return (
    <form
      className="card"
      onSubmit={(event) => {
        event.preventDefault();
        void run(() => client.signIn(code, device));
      }}
    >
      <h2>Sign in</h2>
      <label>
        Code
        <input
          value={code}
          onChange={(event) => setCode(event.target.value)}
          autoComplete="one-time-code"
          autoCapitalize="characters"
          spellCheck={false}
          autoFocus
          required
        />
      </label>
      <label>
        Name of this device
        <input
          value={device}
          onChange={(event) => setDevice(event.target.value)}
          maxLength={64}
          required
        />
      </label>
      <p className="problem" role="alert">
        {problem}
      </p>
      <button className="main" disabled={busy}>
        Sign in
      </button>
    </form>
  );
}
