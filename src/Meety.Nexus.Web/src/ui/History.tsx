import { useEffect, useState } from 'react';
import {
  Button,
  EmptyState,
  ErrorMessage,
  FilterChip,
  IconButton,
  InlineConfirm,
  ItemRow,
  Page,
} from '@meety-labs/ui';
import type { CallType, Client, HistoryState, PastCall } from '../app';
import { Icon } from './icons';
import { PersonAvatar } from './PersonAvatar';
import { outcomeText, whenText } from './texts';
import { useAction } from './useAction';

const typeName = (type: CallType) => (type === 'audio' ? 'Audio' : 'Video');

/** The calls of the user. Shows only what it is given; the commands come from outside. */
export function HistoryView({
  history: { missedOnly, calls, more, fresh, unseen },
  onFilter,
  canCall,
  onCall,
  canChange,
  onOlder,
  asking,
  onAsk,
  onClear,
  problem,
}: {
  history: HistoryState;
  onFilter: (missedOnly: boolean) => void;
  /** New calls are possible now. */
  canCall: boolean;
  /** Called inside the click: it opens the meeting page. */
  onCall: (userId: string, type: CallType) => void;
  /** Older calls can be loaded, and the history cleared. */
  canChange: boolean;
  onOlder: () => void;
  /** Whether to clear is asked now. */
  asking: boolean;
  onAsk: (asking: boolean) => void;
  onClear: () => void;
  problem: string;
}) {
  return (
    <Page title="Call history">
      <div className="filters">
        {[false, true].map((missed) => (
          <FilterChip
            key={String(missed)}
            pressed={missed === missedOnly}
            count={missed ? unseen : undefined}
            onClick={() => onFilter(missed)}
          >
            {missed ? 'Missed' : 'All calls'}
          </FilterChip>
        ))}
      </div>
      <ErrorMessage>{problem}</ErrorMessage>
      {!calls && <EmptyState>Loading…</EmptyState>}
      {calls?.length === 0 && (
        <EmptyState>{missedOnly ? 'No missed calls' : 'No calls yet'}</EmptyState>
      )}
      <ul className="history">
        {calls?.map((call) => (
          <PastCallRow
            key={call.id}
            call={call}
            fresh={fresh.has(call.id)}
            canCall={canCall}
            onCall={onCall}
          />
        ))}
      </ul>
      <div className="actions start">
        {more && (
          <Button disabled={!canChange} onClick={onOlder}>
            Show older
          </Button>
        )}
        {calls && calls.length > 0 && (
          <Button hidden={asking} disabled={!canChange} onClick={() => onAsk(true)}>
            Clear history
          </Button>
        )}
      </div>
      {calls && calls.length > 0 && asking && (
        <InlineConfirm
          label="Clear history"
          tone="danger"
          confirmLabel="Clear"
          cancelLabel="Keep"
          confirmDisabled={!canChange}
          onConfirm={onClear}
          onCancel={() => onAsk(false)}
        >
          Clear all your calls, on all your devices?
        </InlineConfirm>
      )}
    </Page>
  );
}

function PastCallRow({
  call,
  fresh,
  canCall,
  onCall,
}: {
  call: PastCall;
  fresh: boolean;
  canCall: boolean;
  onCall: (userId: string, type: CallType) => void;
}) {
  const { id, type, otherUser, startedAt } = call;
  const name = otherUser?.displayName ?? 'Removed user';
  return (
    <ItemRow
      as="li"
      density="compact"
      leading={<PersonAvatar person={otherUser ?? { id, displayName: name }} size="compact" />}
      title={
        <>
          {name} {fresh && <strong className="new">New</strong>}
        </>
      }
      meta={
        <>
          <span className={call.missed ? 'missed' : undefined}>{outcomeText(call)}</span>
          {` · ${typeName(type)} · `}
          <time dateTime={startedAt}>{whenText(startedAt)}</time>
        </>
      }
      trailing={
        otherUser &&
        call.canCall &&
        (['audio', 'video'] as const).map((kind) => (
          <IconButton
            key={kind}
            label={`${typeName(kind)} call to ${name}`}
            title={`${typeName(kind)} call`}
            icon={<Icon name={kind} />}
            disabled={!canCall}
            onClick={() => onCall(otherUser.id, kind)}
          />
        ))
      }
    />
  );
}

/**
 * The history page: holds what it needs from the client. One action at a time. Whether to clear is
 * asked about the calls on the screen then: if others appear, the question goes away.
 */
export function HistoryPage({
  client,
  history,
  free,
  connected,
}: {
  client: Client;
  history: HistoryState;
  /** New calls are possible. */
  free: boolean;
  connected: boolean;
}) {
  const { busy, problem, run } = useAction();
  const [asked, setAsked] = useState<readonly PastCall[] | null>(null);
  const { calls } = history;
  useEffect(() => client.lookAtHistory(), [client]);

  return (
    <HistoryView
      history={history}
      onFilter={(missed) => client.filterHistory(missed)}
      canCall={free && !busy}
      onCall={(id, type) => void run(() => client.call(id, type))}
      canChange={connected && !busy}
      onOlder={() => void run(client.olderCalls)}
      asking={calls !== null && asked === calls}
      onAsk={(asking) => setAsked(asking ? calls : null)}
      onClear={() => {
        setAsked(null);
        void run(client.clearHistory);
      }}
      problem={problem}
    />
  );
}
