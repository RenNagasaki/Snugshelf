import { render } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { CleanupBanner, KeepAction } from '../cleanup/CleanupSlots';
import { ItemEditAction } from '../item-edit/ItemEditor';
import { ItemStateActions } from '../item-state/ItemStateActions';
import { PlayAction } from '../player/PlayAction';
import { ShowPrefsPanel } from '../player/ShowPrefsPanel';
import { PlaylistAction } from '../playlists/AddToPlaylist';
import type { ItemSlotProps } from './slots';

describe('item slot users without a library item (Discover title, D155)', () => {
  const users = { CleanupBanner, KeepAction, ItemEditAction, ItemStateActions, PlayAction, ShowPrefsPanel, PlaylistAction };

  it.each(Object.entries(users))('%s renders nothing', (_name, Slot: (props: ItemSlotProps) => React.ReactNode) => {
    const { container } = render(<Slot title={{ kind: 'movie', catalogueId: 'tmdb:603', name: 'The Matrix' }} />);
    expect(container.innerHTML).toBe('');
  });
});
