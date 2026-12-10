import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { afterEach, describe, expect, it } from 'vitest';
import { Card, PageHeader, Switch } from './blocks';

afterEach(cleanup);

function ControlledSwitch() {
  const [on, setOn] = useState(false);
  return <Switch label="Theme music" hint="Plays on detail pages" checked={on} onChange={setOn} />;
}

describe('Switch (D129)', () => {
  it('is a switch named by its label and described by its hint', () => {
    render(<ControlledSwitch />);
    const sw = screen.getByRole<HTMLInputElement>('switch', { name: 'Theme music' });
    expect(screen.queryByRole('checkbox')).toBeNull();
    expect(sw.getAttribute('aria-describedby')).toBe(screen.getByText('Plays on detail pages').id);
  });

  it('turns on and off by clicking anywhere on the row text', () => {
    render(<ControlledSwitch />);
    const sw = screen.getByRole<HTMLInputElement>('switch', { name: 'Theme music' });
    fireEvent.click(screen.getByText('Theme music'));
    expect(sw.checked).toBe(true);
    fireEvent.click(screen.getByText('Plays on detail pages'));
    expect(sw.checked).toBe(false);
  });
});

describe('PageHeader and Card', () => {
  it('renders the page title as h2 and the card title at the requested level', () => {
    render(
      <>
        <PageHeader title="Watchlist" lead="Things to watch later" />
        <Card title="Playback" level={4}>
          body
        </Card>
      </>,
    );
    expect(screen.getByRole('heading', { level: 2, name: 'Watchlist' })).toBeTruthy();
    expect(screen.getByRole('heading', { level: 4, name: 'Playback' })).toBeTruthy();
    expect(screen.queryByRole('heading', { level: 3 })).toBeNull();
  });
});
