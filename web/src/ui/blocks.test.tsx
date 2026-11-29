import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { afterEach, describe, expect, it } from 'vitest';
import { Card, PageHeader, Switch, ToggleButton } from './blocks';

afterEach(cleanup);

function ControlledSwitch() {
  const [on, setOn] = useState(false);
  return <Switch label="Theme music" hint="Plays on detail pages" checked={on} onChange={setOn} />;
}

function ControlledToggle({ log }: { readonly log: boolean[] }) {
  const [on, setOn] = useState(true);
  return (
    <ToggleButton
      pressed={on}
      onPressedChange={(next) => {
        log.push(next);
        setOn(next);
      }}
    >
      Watched
    </ToggleButton>
  );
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

describe('ToggleButton (D129)', () => {
  it('reports the opposite state and reflects it in aria-pressed', () => {
    const log: boolean[] = [];
    render(<ControlledToggle log={log} />);
    const button = screen.getByRole('button', { name: 'Watched' });
    expect(button.getAttribute('aria-pressed')).toBe('true');
    fireEvent.click(button);
    fireEvent.click(button);
    expect(log).toEqual([false, true]);
    expect(button.getAttribute('aria-pressed')).toBe('true');
    expect(button.getAttribute('type')).toBe('button');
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
