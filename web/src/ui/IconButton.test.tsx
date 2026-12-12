import { createMemoryHistory, createRootRoute, createRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { createRef } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { IconButton, IconFileInput, IconLink } from './IconButton';
import { iconPaths } from './icons';

afterEach(() => {
  cleanup();
});

const button = (name: string) => screen.getByRole('button', { name });

describe('IconButton', () => {
  it('names the button and the tooltip with the label and shows only a hidden icon', () => {
    render(<IconButton label="Delete Movies" icon="trash" onClick={vi.fn()} />);

    const element = button('Delete Movies');
    expect(element.getAttribute('type')).toBe('button');
    expect(element.className).toBe('icon-button');
    expect(element.getAttribute('data-tip')).toBe('Delete Movies');
    expect(element.textContent).toBe('');
    expect(element.querySelectorAll('svg')).toHaveLength(1);
    expect(element.querySelector('svg')?.getAttribute('aria-hidden')).toBe('true');
    expect(element.querySelector('path')?.getAttribute('d')).toBe(iconPaths.trash);
    expect(element.hasAttribute('aria-pressed')).toBe(false);
    expect(element.hasAttribute('data-tip-pos')).toBe(false);
    expect(element.hasAttribute('data-tip-align')).toBe(false);
    expect(element.hasAttribute('title')).toBe(false);
  });

  it('takes a raw path only through d', () => {
    render(<IconButton label="Mute" d="M1 1" />);

    expect(button('Mute').querySelector('path')?.getAttribute('d')).toBe('M1 1');
  });

  it.each([
    [false, 'false'],
    [true, 'true'],
  ])('sets aria-pressed only for a toggle (pressed %s)', (pressed, expected) => {
    render(<IconButton label="Watched" icon="check" pressed={pressed} />);

    expect(button('Watched').getAttribute('aria-pressed')).toBe(expected);
  });

  it('marks on, danger and the caller class', () => {
    render(<IconButton label="Keep" icon="keep" on tone="danger" className="sidebar-toggle" />);

    expect(button('Keep').className).toBe('icon-button danger is-on sidebar-toggle');
  });

  it('places the tooltip below and aligned to an edge', () => {
    render(<IconButton label="Close" icon="cross" tip="below" tipAlign="end" />);

    expect(button('Close').getAttribute('data-tip-pos')).toBe('below');
    expect(button('Close').getAttribute('data-tip-align')).toBe('end');
  });

  it('passes filled and size to the icon', () => {
    render(<IconButton label="Top shelf" icon="heart" filled size={18} />);

    const svg = button('Top shelf').querySelector('svg');
    expect(svg?.getAttribute('fill')).toBe('currentColor');
    expect(svg?.getAttribute('width')).toBe('18');
    expect(svg?.getAttribute('height')).toBe('18');
  });

  it('draws an unfilled 22 px icon by default', () => {
    render(<IconButton label="Edit" icon="edit" />);

    const svg = button('Edit').querySelector('svg');
    expect(svg?.getAttribute('fill')).toBe('none');
    expect(svg?.getAttribute('width')).toBe('22');
  });

  it('calls the click handler once and not while disabled', () => {
    const onClick = vi.fn();
    const { rerender } = render(<IconButton label="Next" icon="next" onClick={onClick} />);
    fireEvent.click(button('Next'));
    expect(onClick).toHaveBeenCalledTimes(1);

    rerender(<IconButton label="Next" icon="next" onClick={onClick} disabled />);
    fireEvent.click(button('Next'));
    expect(onClick).toHaveBeenCalledTimes(1);
  });

  it('submits its form only when it is the submit button', () => {
    const onSubmit = vi.fn((event: { preventDefault: () => void }) => { event.preventDefault(); });
    render(
      <form onSubmit={onSubmit}>
        <IconButton label="Save" icon="save" submit />
        <IconButton label="Cancel" icon="cross" />
      </form>,
    );

    expect(button('Save').getAttribute('type')).toBe('submit');
    fireEvent.click(button('Cancel'));
    expect(onSubmit).not.toHaveBeenCalled();
    fireEvent.click(button('Save'));
    expect(onSubmit).toHaveBeenCalledTimes(1);
  });

  it('forwards other props and the ref to the button', () => {
    const onKeyDown = vi.fn();
    const ref = createRef<HTMLButtonElement>();
    render(<IconButton ref={ref} label="Move up" icon="up" data-control="up" aria-expanded={false} onKeyDown={onKeyDown} />);

    const element = button('Move up');
    expect(ref.current).toBe(element);
    expect(element.getAttribute('data-control')).toBe('up');
    expect(element.getAttribute('aria-expanded')).toBe('false');
    fireEvent.keyDown(element, { key: 'ArrowUp' });
    expect(onKeyDown).toHaveBeenCalledTimes(1);
  });
});

describe('IconLink', () => {
  it('renders a router link with the href, the name and the icon', async () => {
    const root = createRootRoute({
      component: () => <IconLink to="/item/$id" params={{ id: 'item-7' }} label="Open Item 7" icon="edit" tipAlign="start" />,
    });
    const item = createRoute({ getParentRoute: () => root, path: '/item/$id' });
    const router = createRouter({ routeTree: root.addChildren([item]), history: createMemoryHistory({ initialEntries: ['/'] }) });
    render(<RouterProvider router={router} />);

    const link = await screen.findByRole('link', { name: 'Open Item 7' });
    expect(link.getAttribute('href')).toBe('/item/item-7');
    expect(link.className).toBe('icon-button');
    expect(link.getAttribute('data-tip')).toBe('Open Item 7');
    expect(link.getAttribute('data-tip-align')).toBe('start');
    expect(link.textContent).toBe('');
    expect(link.querySelector('svg')?.getAttribute('aria-hidden')).toBe('true');
    expect(link.querySelector('path')?.getAttribute('d')).toBe(iconPaths.edit);
  });
});

describe('IconFileInput', () => {
  it('names the file input with the label and shows the icon and the tooltip on its label', () => {
    const onChange = vi.fn();
    const ref = createRef<HTMLInputElement>();
    render(<IconFileInput ref={ref} label="Choose picture" icon="upload" tipAlign="end" accept="image/png" onChange={onChange} />);

    const input = screen.getByLabelText<HTMLInputElement>('Choose picture');
    expect(ref.current).toBe(input);
    expect([input.type, input.accept, input.className]).toEqual(['file', 'image/png', 'sr-only icon-file-input']);
    const label = input.labels?.[0];
    expect(input.nextElementSibling).toBe(label);
    expect([label?.className, label?.textContent, label?.getAttribute('data-tip'), label?.getAttribute('data-tip-align')]).toEqual(['icon-button', '', 'Choose picture', 'end']);
    expect(label?.querySelector('svg')?.getAttribute('aria-hidden')).toBe('true');
    expect(label?.querySelector('path')?.getAttribute('d')).toBe(iconPaths.upload);

    fireEvent.change(input, { target: { files: [new File(['x'], 'a.png', { type: 'image/png' })] } });
    expect(onChange).toHaveBeenCalledTimes(1);
  });
});
