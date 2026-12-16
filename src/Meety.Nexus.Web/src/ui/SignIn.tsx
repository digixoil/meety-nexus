import { useEffect, useState } from 'react';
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

/** Asks for a code by e-mail. Whether somebody has the address is not told. */
export function CodeByEmail({
  onRequest,
  sent,
  busy,
  problem,
}: {
  onRequest: (address: string) => void;
  /** Where the last code was asked for. */
  sent: string | null;
  busy: boolean;
  problem: string;
}) {
  const [address, setAddress] = useState('');
  return (
    <form
      className="bymail"
      onSubmit={(event) => {
        event.preventDefault();
        onRequest(address);
      }}
    >
      <p>No code? Get one by e-mail.</p>
      <TextField
        label="E-mail address"
        type="email"
        value={address}
        onChange={(event) => setAddress(event.target.value)}
        autoComplete="email"
        required
      />
      <p role="status">{sent && `If ${sent} belongs to an account, a code is on its way.`}</p>
      <ErrorMessage>{problem}</ErrorMessage>
      <Button type="submit" disabled={busy}>
        Send code
      </Button>
    </form>
  );
}

export function SignIn({ client, offeredCode }: { client: Client; offeredCode: string | null }) {
  const { busy, problem, run } = useAction();
  const email = useAction();
  const [byEmail, setByEmail] = useState(false);
  const [sent, setSent] = useState<string | null>(null);
  useEffect(() => {
    const stop = new AbortController();
    void client
      .signsInByEmail(stop.signal)
      .then((possible) => !stop.signal.aborted && setByEmail(possible));
    return () => stop.abort();
  }, [client]);

  return (
    <div className="signin">
      <SignInForm
        offeredCode={offeredCode}
        deviceName={client.deviceName}
        onSignIn={(code, device) => void run(() => client.signIn(code, device))}
        busy={busy}
        problem={problem}
      />
      {byEmail && (
        <CodeByEmail
          onRequest={(address) =>
            void email.run(async () => {
              setSent(null);
              await client.requestSignInCode(address);
              setSent(address);
            })
          }
          sent={sent}
          busy={email.busy}
          problem={email.problem}
        />
      )}
    </div>
  );
}
