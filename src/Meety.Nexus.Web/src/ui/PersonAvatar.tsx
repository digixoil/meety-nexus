import { Avatar } from '@meety-labs/ui';
import { pictureAddress } from './contactView';

/**
 * A person with their picture, or with initials. The address is the same wherever the client runs:
 * its page reaches the Client API at its own address. Servers before 0.5 send no `picture`.
 */
export function PersonAvatar({
  person: { id, displayName, picture },
  online,
  size,
}: {
  person: { id: string; displayName: string; picture?: string | null };
  /** Known to be connected. Say it in a text, too. */
  online?: boolean;
  size?: 'compact' | 'large';
}) {
  return (
    <Avatar
      name={displayName}
      toneKey={id}
      size={size}
      online={online}
      picture={pictureAddress(id, picture)}
    />
  );
}
