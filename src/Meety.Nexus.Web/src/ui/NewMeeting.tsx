import { useState } from 'react';
import { Button, ButtonLink, ErrorMessage } from '@meety-labs/ui';
import type { Client } from '../app';
import { Icon } from './icons';
import { useAction } from './useAction';

/** A meeting without a call: its link, to open it or to pass it on. The link stays only here. */
export function NewMeeting({ client, connected }: { client: Client; connected: boolean }) {
  const { busy, problem, run } = useAction();
  const [link, setLink] = useState<string | null>(null);
  const [copied, setCopied] = useState<boolean | null>(null);

  if (!link) {
    return (
      <>
        <Button
          icon={<Icon name="video" />}
          disabled={!connected || busy}
          onClick={() =>
            void run(async () => {
              setCopied(null);
              setLink(await client.createMeeting());
            })
          }
        >
          {busy ? 'Creating…' : 'New meeting'}
        </Button>
        <ErrorMessage>{problem}</ErrorMessage>
      </>
    );
  }
  return (
    <section className="callpanel" aria-label="New meeting">
      <p role="status">The meeting is ready</p>
      <p className="note">Whoever has the link can enter.</p>
      <ErrorMessage>{copied === false ? 'The link could not be copied.' : ''}</ErrorMessage>
      <div className="actions">
        <ButtonLink
          variant="primary"
          href={link}
          target="_blank"
          rel="noopener noreferrer"
          icon={<Icon name="external" />}
        >
          Open
        </ButtonLink>
        <Button
          onClick={() =>
            client.copy(link).then(
              () => setCopied(true),
              () => setCopied(false),
            )
          }
        >
          {copied ? 'Copied' : 'Copy link'}
        </Button>
        <Button onClick={() => setLink(null)}>Close</Button>
      </div>
    </section>
  );
}
