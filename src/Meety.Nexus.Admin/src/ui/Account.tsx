import { useState } from 'react';
import type { Session } from '../api';
import { useAction } from './hooks';
import { Field, PageTitle, ProblemLine } from './parts';

export function Account({ session }: { session: Session }) {
  const [password, setPassword] = useState('');
  const [again, setAgain] = useState('');
  const [done, setDone] = useState(false);
  const { busy, problem, run } = useAction(session);
  const different = again !== '' && again !== password;
  return (
    <main>
      <PageTitle>My account</PageTitle>
      <form
        className="card"
        aria-labelledby="password"
        onSubmit={(event) => {
          event.preventDefault();
          setDone(false);
          void run(async () => {
            await session.requests.changePassword(password);
            setPassword('');
            setAgain('');
            setDone(true);
          });
        }}
      >
        <h2 id="password">Change password</h2>
        <Field
          label="New password"
          hint="At least 12 characters"
          type="password"
          value={password}
          onChange={(event) => setPassword(event.target.value)}
          autoComplete="new-password"
          minLength={12}
          maxLength={128}
          required
        />
        <Field
          label="New password again"
          type="password"
          value={again}
          onChange={(event) => setAgain(event.target.value)}
          autoComplete="new-password"
          required
        />
        <ProblemLine text={different ? 'The passwords differ.' : problem} />
        <div className="actions">
          <button className="main" disabled={busy || password === '' || again !== password}>
            Change
          </button>
        </div>
        <p role="status">{done && 'Changed. Your other sessions have ended.'}</p>
      </form>
    </main>
  );
}
