import { useState } from 'react';
import { Button, ErrorMessage, TextField } from '@meety-labs/ui';
import type { Client } from '../app';
import { useAction } from './useAction';

/**
 * The form to sign in. A code from the address is filled in, but not used before the person says
 * so. The fields are a draft of the form; signing in goes out through `onSignIn`.
 */
export function SignInForm({
  offeredCode,
  deviceName,
  onSignIn,
  busy,
  problem,
}: {
  offeredCode: string | null;
  /** A suggestion for the name of this device. */
  deviceName: string;
  /** Called inside the event. */
  onSignIn: (code: string, deviceName: string) => void;
  busy: boolean;
  problem: string;
}) {
  const [code, setCode] = useState(offeredCode ?? '');
  const [device, setDevice] = useState(deviceName);

  return (
    <form
      className="signin"
      onSubmit={(event) => {
        event.preventDefault();
        onSignIn(code, device);
      }}
    >
      <h2>Sign in</h2>
      <TextField
        label="Code"
        value={code}
        onChange={(event) => setCode(event.target.value)}
        autoComplete="one-time-code"
        autoCapitalize="characters"
        spellCheck={false}
        autoFocus
        required
      />
      <TextField
        label="Name of this device"
        value={device}
        onChange={(event) => setDevice(event.target.value)}
        maxLength={64}
        required
      />
      <ErrorMessage>{problem}</ErrorMessage>
      <Button type="submit" variant="primary" disabled={busy}>
        Sign in
      </Button>
    </form>
  );
}

export function SignIn({ client, offeredCode }: { client: Client; offeredCode: string | null }) {
  const { busy, problem, run } = useAction();
  return (
    <SignInForm
      offeredCode={offeredCode}
      deviceName={client.deviceName}
      onSignIn={(code, device) => void run(() => client.signIn(code, device))}
      busy={busy}
      problem={problem}
    />
  );
}
