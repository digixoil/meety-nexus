import { fireEvent, render, screen, within } from '@testing-library/react';
import type { Contact, HistoryState } from '../app';
import { ContactDetail, ContactList } from './Contacts';
import { recentWith } from './contactView';

// The views get data and callbacks only: no client, no server.
const noHistory: HistoryState = {
  missedOnly: false,
  calls: null,
  more: false,
  unseen: 0,
  fresh: new Set(),
};
const ann: Contact = {
  id: 'a',
  loginName: 'ann',
  displayName: 'Ann Berg',
  picture: null,
  canCall: true,
};
const list = (props: Partial<Parameters<typeof ContactList>[0]> = {}) =>
  render(
    <ContactList
      contacts={[ann]}
      online={new Set()}
      text=""
      onText={vi.fn()}
      search={{ status: 'off' }}
      selected={null}
      onSelect={vi.fn()}
      onCall={vi.fn()}
      canCall
      problem=""
      {...props}
    />,
  );

test('a call starts inside the click', () => {
  const onCall = vi.fn();
  list({ onCall });
  fireEvent.click(screen.getByRole('button', { name: 'Video call to Ann Berg' }));
  expect(onCall).toHaveBeenCalledWith('a', 'video');
});

test('earlier results are marked while the present query is asked', () => {
  list({ search: { status: 'searching', query: 'ann b', earlier: [ann] } });
  expect(screen.getByText('Searching…')).toBeInTheDocument();
  const people = screen.getByRole('list').parentElement;
  expect(people).toHaveAttribute('aria-busy', 'true');
  expect(
    within(screen.getByRole('list')).getByRole('button', { name: 'Ann Berg' }),
  ).toBeInTheDocument();
});

test('the problem of a search is shown with it', () => {
  list({ search: { status: 'failed', query: 'ann', problem: 'Nexus cannot be reached.' } });
  expect(screen.getByRole('alert')).toHaveTextContent('Nexus cannot be reached.');
  expect(screen.queryByText('Nobody found')).toBeNull();
});

test('the details tell what the loaded history can tell', () => {
  const detail = (history = noHistory) =>
    render(
      <ContactDetail
        person={ann}
        online={false}
        saved={false}
        canSave
        onSave={vi.fn()}
        canCall
        onCall={vi.fn()}
        call={null}
        recent={recentWith(history, 'a')}
        problem=""
        onBack={vi.fn()}
      />,
    );
  const { unmount } = detail();
  expect(screen.queryByText('No calls yet')).toBeNull(); // Not loaded yet.
  unmount();
  detail({ ...noHistory, calls: [], more: false }).unmount();
  detail({ ...noHistory, calls: [], more: true });
  expect(screen.getByText('None recently')).toBeInTheDocument();
});
