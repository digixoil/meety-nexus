import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import type { Session } from '../api';
import { useAction } from './hooks';

export function Field({
  label,
  hint,
  ...input
}: { label: string; hint?: string } & React.ComponentProps<'input'>) {
  const id = useId();
  return (
    <div className="field">
      <label>
        {label}
        <input spellCheck={false} aria-describedby={hint && id} {...input} />
      </label>
      {hint && <small id={id}>{hint}</small>}
    </div>
  );
}

export const ProblemLine = ({ text }: { text: string }) => (
  <p className="problem" role="alert">
    {text}
  </p>
);

/** The heading of a page gets the focus, so the keyboard and screen readers begin there. */
export function PageTitle({ children }: { children: ReactNode }) {
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => heading.current?.focus(), []);
  return (
    <h1 ref={heading} tabIndex={-1}>
      {children}
    </h1>
  );
}

/** A button that asks once more and says what will happen. */
export function Careful({
  label,
  effect,
  session,
  work,
  disabled,
}: {
  label: string;
  effect: string;
  session: Session;
  work: () => Promise<unknown>;
  disabled?: boolean;
}) {
  const [asking, setAsking] = useState(false);
  const { busy, problem, run } = useAction(session);
  return (
    <div className="careful">
      {asking ? (
        <div role="group" aria-label={label}>
          <p>{effect}</p>
          <div className="actions">
            <button
              className="danger"
              autoFocus
              disabled={busy}
              onClick={() => void run(work).then((done) => done && setAsking(false))}
            >
              {label}
            </button>
            <button disabled={busy} onClick={() => setAsking(false)}>
              Cancel
            </button>
          </div>
        </div>
      ) : (
        <button className="danger" disabled={disabled} onClick={() => setAsking(true)}>
          {label}…
        </button>
      )}
      <ProblemLine text={problem} />
    </div>
  );
}
