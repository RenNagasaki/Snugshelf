import { itemSlotProps } from '../item/slots';
import { act, cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import i18n from 'i18next';
import { useState, type ReactNode } from 'react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import type { ItemDetail } from '../ui/items';
import { arrCoverageKey } from '../ui/libraries';
import { CandidatesPage } from './Candidates';
import { KeepAction } from './CleanupSlots';
import { draftTree, type DraftGroup, type TreeError } from './conditions';
import { useCleanupEvents } from './events';
import { ConditionTree } from './ConditionTree';
import { cleanupKeys } from './keys';
import { AdminKeepsPage, KeepsPage } from './Keeps';
import type { CleanupPreview, CleanupScope } from './model';
import { previewDelayMs, RuleEditor } from './RuleEditor';
import { CreateRuleDialog, RulesPage } from './RuleList';
import { RunsPage } from './Runs';
import { arrMovies, candidate, coverageList, keep, library, movies, rule, run, shows, trashEntry, vocabulary } from './testData';
import { admin, json, problem, route, setup, user, type Handler } from './testHarness';
import { TrashPage } from './Trash';

/** Visible text and drawn path of an icon button (D153): no text, the listed symbol. */
const look = (button: HTMLElement) => [button.textContent, button.querySelector('path')?.getAttribute('d')];

const emptyPreview: CleanupPreview = { count: 0, bytes: 0, items: [], truncated: false };

/** Antworten, die fast jede Seite braucht: Bibliotheken, User, Facetten, Regeln, Läufe, Vorschau ohne Treffer. */
const common =
  (libraries = [movies, shows], over: Handler = () => undefined): Handler =>
  (request, body) => {
    const answer = over(request, body);
    if (answer !== undefined) return answer;
    const path = new URL(request.url).pathname;
    if (path === '/api/v1/libraries') return json(libraries);
    if (path === '/api/v1/users') return json([{ id: 'u1', name: 'anna', role: 'user', isGuest: false, disabled: false }]);
    if (path === '/api/v1/items/facets') return json({ total: 0, genres: [{ value: 'Drama', count: 1 }], years: [], letters: [] });
    if (path === '/api/v1/cleanup/rules') return json([rule()]);
    if (path === '/api/v1/cleanup/runs') return json([]);
    if (path === '/api/v1/cleanup/rules/rule-1/preview') return json(emptyPreview);
    if (path.startsWith('/api/v1/jobs/')) return json({ id: path.split('/').pop(), kind: 'trash-purge', state: 'queued', progress: null, error: null, result: null });
    return undefined;
  };

describe('Bereich cleanup: Seiten (m4-web)', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });
  afterEach(() => {
    cleanup();
    vi.useRealTimers();
  });

  describe('Anlege-Dialog', () => {
    const template = {
      key: 'never-watched-days',
      rule: {
        name: 'Server name',
        scope: 'movie' as const,
        action: 'moveToTrash' as const,
        graceDays: 14,
        conditions: { group: 'and', children: [{ field: 'watchedBy', op: '=', value: 'noUser' }] },
      },
    };

    it('Vorlage: Name übersetzt, Serien-Bibliothek passt den Scope an, POST mit Vorlage und Eingaben', async () => {
      const { calls } = setup(
        (request) => (route(request, 'POST', '/api/v1/cleanup/rules') ? json(rule({ id: 'new-1' }), 201) : undefined),
        <CreateRuleDialog template={template} libraries={[movies, shows]} onClose={vi.fn()} />,
      );
      const name = await screen.findByLabelText<HTMLInputElement>('Name');
      expect(name.value).toBe('Never watched, added 90 days ago');
      fireEvent.click(screen.getByRole('checkbox', { name: 'Shows' }));
      expect(screen.getByLabelText<HTMLSelectElement>('Level').value).toBe('show');
      expect(within(screen.getByLabelText('Level')).queryByRole('option', { name: 'Movie' })).toBeNull();
      expect(screen.getByLabelText<HTMLSelectElement>('Action').value).toBe('moveToTrash');
      fireEvent.click(screen.getByRole('button', { name: 'Create rule' }));
      await waitFor(() => {
        expect(calls.some((c) => c.method === 'POST')).toBe(true);
      });
      expect(calls.find((c) => c.method === 'POST')?.body).toEqual({
        ...template.rule,
        name: 'Never watched, added 90 days ago',
        libraryIds: ['lib-2'],
        scope: 'show',
        action: 'moveToTrash',
      });
    });

    it('409 cleanup.rule.name_taken steht am Namen', async () => {
      setup(
        (request) => (route(request, 'POST', '/api/v1/cleanup/rules') ? problem('cleanup.rule.name_taken', 409) : undefined),
        <CreateRuleDialog template={template} libraries={[movies]} onClose={vi.fn()} />,
      );
      fireEvent.click(await screen.findByRole('checkbox', { name: 'Movies' }));
      fireEvent.click(screen.getByRole('button', { name: 'Create rule' }));
      const alert = await screen.findByRole('alert');
      expect(alert.textContent).toBe('A cleanup rule with this name already exists.');
      expect(alert.closest('.field')?.querySelector('input')).toBe(screen.getByLabelText('Name'));
    });

    const coverage: Handler = (request) => (route(request, 'GET', '/api/v1/integrations/arr/libraries') ? json(coverageList) : undefined);

    it('Aktion: *arr an allen Bibliotheken schlägt deleteViaArr vor und nennt die abweichende Vorlage', async () => {
      const { client } = setup(coverage, <CreateRuleDialog template={template} libraries={[arrMovies, movies]} onClose={vi.fn()} />);
      await waitFor(() => {
        expect(client.getQueryData(arrCoverageKey)).toEqual(coverageList);
      });
      fireEvent.click(screen.getByRole('checkbox', { name: 'Radarr movies' }));
      expect(screen.getByLabelText<HTMLSelectElement>('Action').value).toBe('deleteViaArr');
      expect(screen.getByText('The template suggests: Move to trash.')).toBeDefined();
    });

    it('Aktion: eine Bibliothek ohne abdeckende Instanz sperrt deleteViaArr und nennt den Grund', async () => {
      const { client } = setup(coverage, <CreateRuleDialog template={template} libraries={[arrMovies, movies]} onClose={vi.fn()} />);
      await waitFor(() => {
        expect(client.getQueryData(arrCoverageKey)).toEqual(coverageList);
      });
      fireEvent.click(screen.getByRole('checkbox', { name: 'Radarr movies' }));
      fireEvent.click(screen.getByRole('checkbox', { name: 'Movies' }));
      expect(screen.getByLabelText<HTMLSelectElement>('Action').value).toBe('moveToTrash');
      expect(screen.getByRole('note').textContent).toBe('Sonarr/Radarr manages a chosen library: it downloads the file again unless you delete via Sonarr/Radarr.');
      fireEvent.change(screen.getByLabelText('Action'), { target: { value: 'deleteViaArr' } });
      expect(screen.getByText('\u201cDelete via Sonarr/Radarr\u201d needs a Sonarr/Radarr instance whose root folder covers every chosen library.')).toBeDefined();
      expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Create rule' }).disabled).toBe(true);
    });
  });

  describe('addon for Sonarr and Radarr off', () => {
    const offText = 'The addon for Sonarr and Radarr is disabled or missing. Rules with \u201cDelete via Sonarr/Radarr\u201d can only be armed again once it is active.';
    const coveragePath = '/api/v1/integrations/arr/libraries';
    const answer = (response: () => Response): Handler => (request) => (route(request, 'GET', coveragePath) ? response() : undefined);

    it('the create dialog says so for addon.not_found, shows no error and still suggests the trash', async () => {
      setup(answer(() => problem('addon.not_found', 404)), <CreateRuleDialog template={null} libraries={[arrMovies]} onClose={vi.fn()} />);
      expect((await screen.findByRole('note')).textContent).toBe(offText);
      fireEvent.click(screen.getByRole('checkbox', { name: 'Radarr movies' }));
      expect(screen.getByLabelText<HTMLSelectElement>('Action').value).toBe('moveToTrash');
      expect(screen.getAllByRole('note').map((n) => n.textContent)).toEqual([offText]);
      expect(screen.queryByRole('alert')).toBeNull();
    });

    it('the editor of a rule that deletes via Sonarr/Radarr says so next to the action', async () => {
      const handler: Handler = (request) =>
        route(request, 'GET', coveragePath)
          ? problem('addon.not_found', 404)
          : route(request, 'GET', '/api/v1/libraries')
            ? json([arrMovies])
            : undefined;
      setup(handler, <RuleEditor rule={rule({ action: 'deleteViaArr', libraryIds: [arrMovies.id] })} vocabulary={vocabulary} />);
      expect((await screen.findByText(offText)).getAttribute('role')).toBe('note');
      expect(screen.getByLabelText<HTMLSelectElement>('Action').value).toBe('deleteViaArr');
    });

    it('a cached coverage no longer counts once the addon is off', async () => {
      let off = false;
      const { client } = setup(answer(() => (off ? problem('addon.not_found', 404) : json(coverageList))), <CreateRuleDialog template={null} libraries={[arrMovies]} onClose={vi.fn()} />);
      await waitFor(() => {
        expect(client.getQueryData(arrCoverageKey)).toEqual(coverageList);
      });
      expect(screen.queryByRole('note')).toBeNull();
      off = true;
      await client.invalidateQueries({ queryKey: arrCoverageKey });
      expect((await screen.findByRole('note')).textContent).toBe(offText);
      fireEvent.click(screen.getByRole('checkbox', { name: 'Radarr movies' }));
      expect(screen.getByLabelText<HTMLSelectElement>('Action').value).toBe('moveToTrash');
    });

    it('another error of the coverage does not say that the addon is off', async () => {
      const { client } = setup(answer(() => problem('server.internal_error', 500)), <CreateRuleDialog template={null} libraries={[arrMovies]} onClose={vi.fn()} />);
      await waitFor(() => {
        expect(client.getQueryState(arrCoverageKey)?.status).toBe('error');
      });
      expect(screen.queryByRole('note')).toBeNull();
    });
  });

  describe('Bedingungsbaum', () => {
    function Tree({ initial, scope = 'movie', errors = [], suggestions }: { initial: DraftGroup; scope?: CleanupScope; errors?: TreeError[]; suggestions?: ReadonlyMap<string, readonly string[]> }) {
      const [root, setRoot] = useState(initial);
      return (
        <>
          <ConditionTree vocabulary={vocabulary} root={root} scope={scope} onChange={setRoot} errors={errors} {...(suggestions === undefined ? {} : { suggestions })} />
          <output data-testid="tree">{JSON.stringify(root, (k, v: unknown) => (k === 'id' || k === 'kind' ? undefined : v))}</output>
        </>
      );
    }
    const tree = () => JSON.parse(screen.getByTestId('tree').textContent) as { children: { field?: string; children?: unknown[] }[] };

    it('hinzufügen, verschachteln, entfernen; Fokus danach auf dem vorherigen Knoten', async () => {
      setup(() => undefined, <Tree initial={draftTree(null)} />);
      const field = await screen.findByLabelText('New condition in All conditions');
      fireEvent.change(field, { target: { value: 'sizeGb' } });
      fireEvent.click(screen.getByRole('button', { name: 'Add condition to All conditions' }));
      fireEvent.click(screen.getByRole('button', { name: 'Add group to All conditions' }));
      fireEvent.click(screen.getByRole('button', { name: 'Add condition to Group 2' }));
      expect(tree().children.map((c) => c.field ?? 'group')).toEqual(['sizeGb', 'group']);
      expect(tree().children[1]?.children).toHaveLength(1);
      expect(look(screen.getByRole('button', { name: 'Remove condition 1' }))).toEqual(['', iconPaths.cross]);
      expect(look(screen.getByRole('button', { name: 'Remove group 2' }))).toEqual(['', iconPaths.cross]);
      fireEvent.click(screen.getByRole('button', { name: 'Remove group 2' }));
      expect(tree().children.map((c) => c.field)).toEqual(['sizeGb']);
      expect(document.activeElement).toBe(screen.getByRole('group', { name: 'Condition 1' }));
    });

    it('Operatoren passen zum Feld, Menü ohne diskFreePercent und tag notIn in Untergruppen, ohne hasNewerVersion außerhalb mediaVersion', async () => {
      setup(() => undefined, <Tree initial={draftTree({ group: 'and', children: [{ field: 'lastPlayedDaysAgo', op: '>', value: 30 }, { group: 'or', children: [] }] })} />);
      const ops = await screen.findByLabelText('Operator of condition 1');
      expect(within(ops).getAllByRole('option').map((o) => o.textContent)).toEqual(['more than', 'less than', 'never']);
      const top = within(screen.getByLabelText('New condition in All conditions')).getAllByRole('option').map((o) => o.getAttribute('value'));
      expect(top).toContain('diskFreePercent');
      expect(top).not.toContain('hasNewerVersion');
      const nested = within(screen.getByLabelText('New condition in Group 2')).getAllByRole('option').map((o) => o.getAttribute('value'));
      expect(nested).not.toContain('diskFreePercent');
      fireEvent.change(screen.getByLabelText('New condition in Group 2'), { target: { value: 'tag' } });
      fireEvent.click(screen.getByRole('button', { name: 'Add condition to Group 2' }));
      expect(within(screen.getByLabelText('Operator of condition 2.1')).getAllByRole('option').map((o) => o.getAttribute('value'))).toEqual(['in']);
      cleanup();
      setup(() => undefined, <Tree initial={draftTree(null)} scope="mediaVersion" />);
      expect(within(await screen.findByLabelText('New condition in All conditions')).getAllByRole('option').map((o) => o.getAttribute('value'))).toContain('hasNewerVersion');
    });

    it('Listen-Felder bekommen die Vorschläge ihres Felds, andere keine', async () => {
      const initial = draftTree({ group: 'and', children: [{ field: 'tag', op: 'in', value: [] }, { field: 'genre', op: 'in', value: [] }, { field: 'sizeGb', op: '<', value: 1 }] });
      setup(() => undefined, <Tree initial={initial} suggestions={new Map([['tag', ['Archiv', 'Kult']], ['genre', ['Drama']]])} />);
      const options = (n: string) => {
        const list = screen.getByLabelText(`Value of condition ${n}`).getAttribute('list');
        return list === null ? null : [...(document.getElementById(list)?.querySelectorAll('option') ?? [])].map((o) => o.value);
      };
      await screen.findByLabelText('Value of condition 1');
      expect(options('1')).toEqual(['Archiv', 'Kult']);
      expect(options('2')).toEqual(['Drama']);
      expect(options('3')).toBeNull();
    });

    const twoLevels = draftTree({
      group: 'and',
      children: [
        { field: 'sizeGb', op: '<', value: 1 },
        { group: 'or', children: [{ field: 'addedDaysAgo', op: '>', value: 1 }, { field: 'rating', op: '<', value: 5 }] },
      ],
    });

    it('Fehlerpfad ohne Präfix landet an der Bedingung, am Knoten bzw. am Baum', async () => {
      setup(() => undefined, <Tree initial={twoLevels} errors={[{ path: 'children[1].children[1]', part: 'op', key: null }]} />);
      const condition = await screen.findByRole('group', { name: 'Condition 2.2' });
      expect(within(condition).getByRole('alert').textContent).toBe('A condition is invalid.');
      expect(screen.getByLabelText('Operator of condition 2.2').getAttribute('aria-invalid')).toBe('true');
      expect(screen.getByLabelText('Operator of condition 1').getAttribute('aria-invalid')).toBeNull();
      cleanup();
      setup(() => undefined, <Tree initial={twoLevels} errors={[{ path: 'children[1]', part: null, key: null }]} />);
      const group = await screen.findByRole('group', { name: 'Group 2' });
      expect(within(group).getAllByRole('alert')[0]?.closest('fieldset')).toBe(group);
      cleanup();
      setup(() => undefined, <Tree initial={twoLevels} errors={[{ path: '', part: null, key: null }]} />);
      expect((await screen.findByRole('alert')).closest('fieldset')).toBeNull();
    });
  });

  describe('Editor, Vorschau, Scharf schalten', () => {
    const items = [
      { itemId: 'a', mediaVersionId: null, title: 'Alpha', bytes: 1_000_000_000, reasons: ['addedDaysAgo'], waitingFor: ['anna', 'ben'], keptBy: null },
      { itemId: 'b', mediaVersionId: null, title: 'Beta', bytes: 2_000_000_000, reasons: ['addedDaysAgo'], waitingFor: [], keptBy: ['anna'] },
      { itemId: 'c', mediaVersionId: null, title: 'Gamma', bytes: 3_000_000_000, reasons: ['cleanup.arr_unavailable'], waitingFor: [], keptBy: null },
    ];

    it('offers no clips library in the library choice', async () => {
      setup(common([movies, library({ id: 'lib-c', name: 'Filler', type: 'clips' })]), <RuleEditor rule={rule()} vocabulary={vocabulary} />);
      const choice = await screen.findByRole('group', { name: 'Libraries' });
      await waitFor(() => { expect(within(choice).queryByRole('checkbox', { name: 'Movies' })).not.toBeNull(); });
      expect(within(choice).getAllByRole('checkbox')).toHaveLength(1);
      expect(within(choice).queryByRole('checkbox', { name: 'Filler' })).toBeNull();
    });

    it('Vorschau: drei Gruppen, Zahl aus count, Code in reasons als Text, wartet auf, gekürzt', async () => {
      setup(common(undefined, (request) => (route(request, 'POST', '/api/v1/cleanup/rules/rule-1/preview') ? json({ count: 37, bytes: 412_000_000_000, items, truncated: true }) : undefined)), <RuleEditor rule={rule()} vocabulary={vocabulary} />);
      expect(await screen.findByText('This rule would match 37 items now (412 GB).')).toBeDefined();
      const matched = screen.getByRole('region', { name: 'Matches' });
      expect(within(matched).getByRole('link', { name: 'Alpha' })).toBeDefined();
      expect(matched.textContent).toContain('waiting for: anna, ben');
      expect(matched.textContent).toContain('Added (days ago)');
      expect(within(screen.getByRole('region', { name: 'Kept by a keep mark' })).getByText(/kept by anna/)).toBeDefined();
      expect(screen.getByRole('region', { name: /^Unknown/ }).textContent).toContain('Sonarr/Radarr is not reachable.');
      expect(screen.getByText('List shortened.')).toBeDefined();
    });

    it('Vorschau verzögert den Entwurf um 500 ms und bricht die alte Anfrage ab', async () => {
      vi.useFakeTimers({ shouldAdvanceTime: true });
      const { calls } = setup(
        common(undefined, (request, body) =>
          route(request, 'POST', '/api/v1/cleanup/rules/rule-1/preview') && body != null
            ? (body as { graceDays: number }).graceDays === 8
              ? new Promise<Response>(() => undefined)
              : json(emptyPreview)
            : undefined,
        ),
        <RuleEditor rule={rule()} vocabulary={vocabulary} />,
      );
      const grace = await screen.findByLabelText('Grace period (days)');
      const drafts = () => calls.filter((c) => c.path.endsWith('/preview') && c.body != null);
      fireEvent.change(grace, { target: { value: '8' } });
      act(() => {
        vi.advanceTimersByTime(previewDelayMs - 100);
      });
      expect(drafts()).toHaveLength(0);
      act(() => {
        vi.advanceTimersByTime(100);
      });
      await waitFor(() => {
        expect(drafts()).toHaveLength(1);
      });
      expect(screen.getByText('Preview running …')).toBeDefined();
      fireEvent.change(grace, { target: { value: '9' } });
      act(() => {
        vi.advanceTimersByTime(previewDelayMs);
      });
      await waitFor(() => {
        expect(drafts()).toHaveLength(2);
      });
      expect(drafts()[0]?.signal.aborted).toBe(true);
      expect((drafts()[1]?.body as { graceDays: number }).graceDays).toBe(9);
    });

    it('arm ist mit ungespeicherten Änderungen gesperrt, Fehlercode als Text', async () => {
      setup(common(undefined, (request) => (route(request, 'POST', '/api/v1/cleanup/rules/rule-1/arm') ? problem('cleanup.rule.read_only_mount', 409) : undefined)), <RuleEditor rule={rule()} vocabulary={vocabulary} />);
      const arm = await screen.findByRole('button', { name: 'Arm' });
      expect(look(screen.getByRole('button', { name: 'Delete rule' }))).toEqual(['', iconPaths.trash]);
      fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Other' } });
      expect(arm).toHaveProperty('disabled', true);
      expect(screen.getByText('Save first: arming and running use the saved rule.')).toBeDefined();
      fireEvent.click(screen.getByRole('button', { name: 'Discard changes' }));
      fireEvent.click(arm);
      expect(await screen.findByText(/Arm the rule\? Action: Move to trash\. Libraries: Movies\. Matches now: 0\./)).toBeDefined();
      fireEvent.click(screen.getByRole('button', { name: 'Arm now' }));
      expect((await screen.findByRole('alert')).textContent).toBe('A library folder is mounted read-only, the action cannot delete there.');
    });

    it('history_baseline_missing: Bestätigen ruft POST /libraries/{id}/history-baseline je genannter Bibliothek', async () => {
      const { calls } = setup(
        common([movies, shows], (request) =>
          route(request, 'POST', '/api/v1/cleanup/rules/rule-1/arm')
            ? problem('cleanup.rule.history_baseline_missing', 409, { libraries: ['lib-1', 'lib-2'] })
            : request.method === 'POST' && new URL(request.url).pathname.endsWith('/history-baseline')
              ? json({ ...movies, historyBaselineAt: '2026-11-26T00:00:00Z' })
              : undefined,
        ),
        <RuleEditor rule={rule({ libraryIds: ['lib-1', 'lib-2'], scope: 'mediaVersion' })} vocabulary={vocabulary} />,
      );
      fireEvent.click(await screen.findByRole('button', { name: 'Arm' }));
      fireEvent.click(await screen.findByRole('button', { name: 'Arm now' }));
      for (const name of ['Movies', 'Shows']) {
        fireEvent.click(await screen.findByRole('button', { name: `Confirm no earlier history for ${name}` }));
        expect(screen.getByText(`Confirm that ${name} has no earlier watch history? After that only plays in Snugshelf count.`)).toBeDefined();
        fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
        await waitFor(() => {
          expect(screen.queryByRole('button', { name: `Confirm no earlier history for ${name}` })).toBeNull();
        });
      }
      const baselines = calls.filter((c) => c.path.endsWith('/history-baseline'));
      expect(baselines.map((c) => [c.method, c.path, c.body])).toEqual([
        ['POST', '/api/v1/libraries/lib-1/history-baseline', undefined],
        ['POST', '/api/v1/libraries/lib-2/history-baseline', undefined],
      ]);
      expect(screen.getByText('All confirmed. Arm the rule again.')).toBeDefined();
    });

    it('scharfe Regel: Änderung am Treffer wird vor dem Speichern angekündigt, Name allein nicht', async () => {
      const armed = rule({ dryRun: false, armedAt: '2026-11-20T00:00:00Z' });
      const { calls } = setup(
        common(undefined, (request, body) =>
          route(request, 'PUT', '/api/v1/cleanup/rules/rule-1') ? json({ ...armed, ...(body as object), version: 4, dryRun: true, dryRunReason: 'cleanup.rule.changed' }) : undefined,
        ),
        <RuleEditor rule={armed} vocabulary={vocabulary} />,
      );
      fireEvent.change(await screen.findByLabelText('Grace period (days)'), { target: { value: '9' } });
      fireEvent.click(screen.getByRole('button', { name: 'Save' }));
      expect(screen.getByText(/Saving sends it back to dry run/)).toBeDefined();
      expect(calls.some((c) => c.method === 'PUT')).toBe(false);
      fireEvent.click(screen.getByRole('button', { name: 'Save and back to dry run' }));
      expect(await screen.findByText('dry run: The rule was changed and runs as a dry run again.')).toBeDefined();
      cleanup();
      const second = setup(common(undefined, (request) => (route(request, 'PUT', '/api/v1/cleanup/rules/rule-1') ? json({ ...armed, name: 'Renamed', version: 4 }) : undefined)), <RuleEditor rule={armed} vocabulary={vocabulary} />);
      fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'Renamed' } });
      fireEvent.click(screen.getByRole('button', { name: 'Save' }));
      await waitFor(() => {
        expect(second.calls.some((c) => c.method === 'PUT')).toBe(true);
      });
    });

    it('400 condition_invalid beim Speichern markiert die Bedingung aus dem Pfad', async () => {
      setup(
        common(undefined, (request) => (route(request, 'PUT', '/api/v1/cleanup/rules/rule-1') ? problem('cleanup.rule.condition_invalid', 400, { path: 'children[0].value' }) : undefined)),
        <RuleEditor rule={rule()} vocabulary={vocabulary} />,
      );
      fireEvent.change(await screen.findByLabelText('Grace period (days)'), { target: { value: '9' } });
      fireEvent.click(screen.getByRole('button', { name: 'Save' }));
      const condition = screen.getByRole('group', { name: 'Condition 1' });
      expect((await within(condition).findByRole('alert')).textContent).toBe('A condition is invalid.');
      expect(screen.getByLabelText('Value of condition 1').getAttribute('aria-invalid')).toBe('true');
    });

    it('409 item.conflict: Hinweis und Neu laden', async () => {
      const { calls } = setup(
        common(undefined, (request) =>
          route(request, 'PUT', '/api/v1/cleanup/rules/rule-1') ? problem('item.conflict', 409) : route(request, 'GET', '/api/v1/cleanup/rules/rule-1') ? json(rule({ name: 'Fresh', version: 9 })) : undefined,
        ),
        <RuleEditor rule={rule()} vocabulary={vocabulary} />,
      );
      fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'Mine' } });
      fireEvent.click(screen.getByRole('button', { name: 'Save' }));
      fireEvent.click(await screen.findByRole('button', { name: 'Reload' }));
      await waitFor(() => {
        expect(screen.getByLabelText<HTMLInputElement>('Name').value).toBe('Fresh');
      });
      expect(calls.filter((c) => c.method === 'GET' && c.path === '/api/v1/cleanup/rules/rule-1')).toHaveLength(1);
    });
  });

  describe('Läufe', () => {
    it('angehaltener Lauf: Grenze mit Zählern, Freigeben mit Bestätigung, Verwerfen', async () => {
      const paused = run({ state: 'paused', pausedReason: 'limits', items: 3, bytes: 5_000_000_000 });
      const { calls } = setup(
        common(undefined, (request) => {
          if (route(request, 'GET', '/api/v1/cleanup/runs')) return json([paused]);
          if (route(request, 'POST', '/api/v1/cleanup/runs/run-1/approve')) return json({ ...paused, state: 'running', pausedReason: null });
          if (route(request, 'POST', '/api/v1/cleanup/runs/run-1/discard')) return problem('cleanup.run_not_paused', 409);
          return undefined;
        }),
        <RunsPage />,
      );
      const region = await screen.findByRole('region', { name: 'Paused runs' });
      expect(await within(region).findByText(/Limit reached: 3 items \/ 5 GB\./)).toBeDefined();
      fireEvent.click(within(region).getByRole('button', { name: 'Discard' }));
      fireEvent.click(within(region).getByRole('button', { name: 'Discard' }));
      expect((await within(region).findByRole('alert')).textContent).toBe('The run is not paused.');
      fireEvent.click(within(region).getByRole('button', { name: 'Approve' }));
      expect(screen.getByText('Approve the run? It continues and deletes.')).toBeDefined();
      fireEvent.click(within(region).getByRole('button', { name: 'Approve' }));
      await waitFor(() => {
        expect(calls.some((c) => c.path === '/api/v1/cleanup/runs/run-1/approve')).toBe(true);
      });
    });

    it('Event cleanup-run aktualisiert die Liste ohne Netz, ein unbekannter Lauf lädt neu', async () => {
      const { calls, send } = setup(common(undefined, (request) => (route(request, 'GET', '/api/v1/cleanup/runs') ? json([run()]) : undefined)), <WithEvents><RunsPage /></WithEvents>);
      const table = await screen.findByRole('table', { name: 'Runs' });
      expect(await within(table).findByText('running')).toBeDefined();
      const loads = () => calls.filter((c) => c.path === '/api/v1/cleanup/runs').length;
      const before = loads();
      send('cleanup-run', { runId: 'run-1', ruleId: 'rule-1', state: 'paused', pausedReason: 'limits', items: 4, bytes: 0 });
      expect(await within(table).findByText('paused, waiting for approval (limit reached)')).toBeDefined();
      expect(within(table).getAllByRole('cell').map((c) => c.textContent)).toContain('4');
      expect(loads()).toBe(before);
      send('cleanup-run', { runId: 'run-2', ruleId: 'rule-1', state: 'running', pausedReason: null, items: 0, bytes: 0 });
      await waitFor(() => {
        expect(loads()).toBe(before + 1);
      });
    });

    it('Regel-Liste zeigt lastRun der Regel, cleanup-run pflegt ihn, ein neuer Lauf lädt die Regeln neu, ohne GET /cleanup/runs', async () => {
      const { calls, send } = setup(
        common(undefined, (request) => (route(request, 'GET', '/api/v1/cleanup/rules') ? json([rule({ lastRun: run() }), rule({ id: 'rule-2', name: 'Unrun' })]) : undefined)),
        <WithEvents><RulesPage /></WithEvents>,
      );
      const row = (name: string) => screen.getByRole('link', { name }).closest('tr') as HTMLElement;
      expect(await screen.findByRole('link', { name: /running/ })).toBeDefined();
      expect(within(row('Unrun')).getAllByRole('cell').at(-1)?.textContent).toBe('–');
      const loads = () => calls.filter((c) => c.path === '/api/v1/cleanup/rules').length;
      const before = loads();
      send('cleanup-run', { runId: 'run-1', ruleId: 'rule-1', state: 'paused', pausedReason: 'limits', items: 4, bytes: 0 });
      expect(await screen.findByRole('link', { name: /paused/ })).toBeDefined();
      expect(loads()).toBe(before);
      send('cleanup-run', { runId: 'run-9', ruleId: 'rule-1', state: 'running', pausedReason: null, items: 0, bytes: 0 });
      await waitFor(() => {
        expect(loads()).toBe(before + 1);
      });
      expect(calls.some((c) => c.path === '/api/v1/cleanup/runs')).toBe(false);
    });
  });

  describe('Kandidaten', () => {
    it('Cursor und Filter: nächste Seite mit cursor, Filter als Parameter', async () => {
      const { calls } = setup(
        common(undefined, (request) => {
          const url = new URL(request.url);
          if (url.pathname !== '/api/v1/cleanup/candidates') return undefined;
          if (url.searchParams.get('cursor') === 'c2') return json({ items: [candidate({ id: 'cand-2', title: 'Beta' })], nextCursor: null });
          return json({ items: [candidate({ state: 'failed', lastError: 'cleanup.arr_mismatch', attempts: 2 })], nextCursor: 'c2' });
        }),
        <CandidatesPage />,
      );
      expect(await screen.findByRole('link', { name: 'Alpha' })).toBeDefined();
      expect(screen.getByText(/failed · Sonarr\/Radarr knows the file with another path or size, nothing is deleted\. · 2 attempts/)).toBeDefined();
      expect(look(screen.getByRole('button', { name: 'Load more' }))).toEqual(['', iconPaths.chevronDown]);
      fireEvent.click(screen.getByRole('button', { name: 'Load more' }));
      expect(await screen.findByRole('link', { name: 'Beta' })).toBeDefined();
      expect(screen.queryByRole('button', { name: 'Load more' })).toBeNull();
      fireEvent.change(screen.getByLabelText('State'), { target: { value: 'pending' } });
      fireEvent.change(await screen.findByLabelText('Library'), { target: { value: 'lib-2' } });
      await waitFor(() => {
        const last = calls.filter((c) => c.path === '/api/v1/cleanup/candidates').at(-1);
        expect(new URLSearchParams(last?.search).get('state')).toBe('pending');
        expect(new URLSearchParams(last?.search).get('libraryId')).toBe('lib-2');
      });
    });

    it('library-changed und cleanup-candidate verwerfen alle Kandidaten-Abfragen', async () => {
      const { calls, send, client } = setup(
        common(undefined, (request) => (route(request, 'GET', '/api/v1/cleanup/candidates') ? json({ items: [candidate()], nextCursor: null }) : undefined)),
        <WithEvents><CandidatesPage /></WithEvents>,
      );
      await screen.findByRole('link', { name: 'Alpha' });
      client.setQueryData(cleanupKeys.candidates({ other: true }), { pages: [], pageParams: [] });
      const loads = () => calls.filter((c) => c.path === '/api/v1/cleanup/candidates').length;
      const before = loads();
      send('library-changed', { libraryId: 'lib-9' });
      await waitFor(() => {
        expect(loads()).toBe(before + 1);
      });
      expect(client.getQueryState(cleanupKeys.candidates({ other: true }))?.isInvalidated).toBe(true);
      send('cleanup-candidate', { itemId: 'item-1', libraryId: 'lib-1', state: 'kept', deleteAt: null });
      await waitFor(() => {
        expect(loads()).toBe(before + 2);
      });
    });

    it('Admin-Schutz je Zeile mit Hinweis auf das ganze Item', async () => {
      const { calls } = setup(
        common(undefined, (request) =>
          route(request, 'GET', '/api/v1/cleanup/candidates') ? json({ items: [candidate()], nextCursor: null }) : route(request, 'POST', '/api/v1/items/item-1/keep') ? json(keep({ locked: true })) : undefined,
        ),
        <CandidatesPage />,
      );
      expect(look(await screen.findByRole('button', { name: 'Protect Alpha' }))).toEqual(['', iconPaths.shield]);
      fireEvent.click(screen.getByRole('button', { name: 'Protect Alpha' }));
      expect(screen.getByText(/It applies to the whole item with all versions/)).toBeDefined();
      fireEvent.click(screen.getByRole('button', { name: 'Protect' }));
      await waitFor(() => {
        expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ locked: true });
      });
    });
  });

  describe('Behalten', () => {
    const item = (badge: ItemDetail['cleanup']) => ({ id: 'item-1', title: 'Alpha', externalIds: {}, cleanup: badge }) as unknown as ItemDetail;

    it('behalten mit Ablauf (Ende des lokalen Tages) und Notiz', async () => {
      const { calls } = setup((request) => (route(request, 'POST', '/api/v1/items/item-1/keep') ? json(keep()) : undefined), <KeepAction {...itemSlotProps(item(null))} />, user);
      fireEvent.click(await screen.findByRole('button', { name: 'Keep' }));
      fireEvent.change(screen.getByLabelText('Keep until (optional)'), { target: { value: '2031-03-31' } });
      fireEvent.change(screen.getByLabelText('Note (optional)'), { target: { value: ' Für den Urlaub ' } });
      fireEvent.click(screen.getByRole('button', { name: 'Keep item' }));
      await waitFor(() => {
        expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ expiresAt: new Date(2031, 2, 31, 23, 59, 59, 999).toISOString(), reason: 'Für den Urlaub' });
      });
      expect(screen.queryByRole('button', { name: 'Protect' })).toBeNull();
    });

    it('entfernen, Admin-Schutz nur für Admins', async () => {
      const { calls } = setup(
        (request) => (request.method === 'DELETE' ? new Response(null, { status: 204 }) : undefined),
        <KeepAction {...itemSlotProps(item({ deleteAt: null, action: null, keptByMe: true, keptByMeUntil: null, locked: true, ruleNames: null }))} />,
        admin,
      );
      expect(look(await screen.findByRole('button', { name: 'Kept without an end – stop keeping' }))).toEqual(['', iconPaths.keep]);
      expect(look(screen.getByRole('button', { name: 'Remove admin lock' }))).toEqual(['', iconPaths.shield]);
      fireEvent.click(screen.getByRole('button', { name: 'Kept without an end – stop keeping' }));
      fireEvent.click(screen.getByRole('button', { name: 'Remove admin lock' }));
      await waitFor(() => {
        expect(calls.filter((c) => c.method === 'DELETE').map((c) => c.search)).toEqual(['', '?locked=true']);
      });
    });

    it('the kept button names how long the own mark holds, as name and tooltip, in the local day', async () => {
      await i18n.changeLanguage('de');
      try {
        const endOfYear = new Date(2026, 11, 31, 23, 59, 59, 999).toISOString();
        const badge = { deleteAt: null, action: null, keptByMe: true, locked: false, ruleNames: null };
        setup(() => undefined, <KeepAction {...itemSlotProps(item({ ...badge, keptByMeUntil: endOfYear }))} />, user);
        const timed = await screen.findByRole('button', { name: 'Behalten bis 31.12.2026 – nicht mehr behalten' });
        expect(timed.getAttribute('data-tip')).toBe('Behalten bis 31.12.2026 – nicht mehr behalten');
        cleanup();
        setup(() => undefined, <KeepAction {...itemSlotProps(item({ ...badge, keptByMeUntil: null }))} />, user);
        const openEnded = await screen.findByRole('button', { name: 'Ohne Ende behalten – nicht mehr behalten' });
        expect(openEnded.getAttribute('data-tip')).toBe('Ohne Ende behalten – nicht mehr behalten');
        cleanup();
        setup(() => undefined, <KeepAction {...itemSlotProps(item(null))} />, user);
        expect((await screen.findByRole('button', { name: 'Behalten' })).getAttribute('data-tip')).toBe('Behalten');
      } finally {
        await i18n.changeLanguage('en');
      }
    });

    it('the kept button in English names the day of the own mark', async () => {
      setup(
        () => undefined,
        <KeepAction {...itemSlotProps(item({ deleteAt: null, action: null, keptByMe: true, keptByMeUntil: new Date(2026, 11, 31, 23, 59, 59, 999).toISOString(), locked: false, ruleNames: null }))} />,
        user,
      );
      expect((await screen.findByRole('button', { name: 'Kept until 12/31/2026 – stop keeping' })).getAttribute('data-tip')).toBe('Kept until 12/31/2026 – stop keeping');
    });

    it('keep.quota_exceeded als Text mit Link auf /keeps', async () => {
      setup((request) => (route(request, 'POST', '/api/v1/items/item-1/keep') ? problem('keep.quota_exceeded', 409) : undefined), <KeepAction {...itemSlotProps(item(null))} />, user);
      fireEvent.click(await screen.findByRole('button', { name: 'Keep' }));
      fireEvent.click(screen.getByRole('button', { name: 'Keep item' }));
      expect((await screen.findByRole('alert')).textContent).toBe('The quota for keep marks is reached.');
      expect(screen.getByRole('link', { name: 'Manage my keep marks' }).getAttribute('href')).toBe('/keeps');
    });

    it('/keeps: Kontingent wie der Server (ohne locked und abgelaufene), abgelaufene markiert, entfernen', async () => {
      const { calls } = setup(
        (request) => {
          const path = new URL(request.url).pathname;
          if (path === '/api/v1/users/me') return json({ id: 'u1', name: 'anna', maxKeepMarks: 20 });
          if (path === '/api/v1/users/me/keeps')
            return json([keep(), keep({ id: 'k2', itemId: 'item-2', title: 'Old', expiresAt: '2020-01-01T00:00:00Z' }), keep({ id: 'k3', itemId: 'item-3', title: 'Locked', locked: true })]);
          if (request.method === 'DELETE') return new Response(null, { status: 204 });
          return undefined;
        },
        <KeepsPage />,
        user,
      );
      expect(await screen.findByText('1 of 20 keep marks used')).toBeDefined();
      expect(screen.getByRole('link', { name: 'Old' }).parentElement?.textContent).toContain('expired');
      expect(screen.queryByRole('button', { name: 'Stop keeping Locked' })).toBeNull();
      expect(look(screen.getByRole('button', { name: 'Stop keeping Alpha' }))).toEqual(['', iconPaths.cross]);
      fireEvent.click(screen.getByRole('button', { name: 'Stop keeping Alpha' }));
      await waitFor(() => {
        expect(calls.find((c) => c.method === 'DELETE')?.path).toBe('/api/v1/items/item-1/keep');
      });
    });
  });

  describe('Papierkorb', () => {
    it('wiederherstellen; Fehler als Text', async () => {
      const { calls } = setup(
        (request) =>
          route(request, 'GET', '/api/v1/cleanup/trash')
            ? json({ items: [trashEntry()], nextCursor: null })
            : route(request, 'POST', '/api/v1/cleanup/trash/trash-1/restore')
              ? problem('cleanup.trash_target_exists', 409)
              : undefined,
        <TrashPage />,
      );
      expect(await screen.findByText('/media/movies/Alpha/Alpha.mkv')).toBeDefined();
      expect(look(screen.getByRole('button', { name: 'Restore Alpha' }))).toEqual(['', iconPaths.restore]);
      fireEvent.click(screen.getByRole('button', { name: 'Restore Alpha' }));
      expect((await screen.findByRole('alert')).textContent).toBe('A file already exists at the original location, it is not overwritten.');
      expect(calls.filter((c) => c.method === 'POST').map((c) => c.path)).toEqual(['/api/v1/cleanup/trash/trash-1/restore']);
    });

    it('endgültig löschen mit Bestätigung → JobStatus', async () => {
      const { calls } = setup(
        common(undefined, (request) =>
          route(request, 'GET', '/api/v1/cleanup/trash') ? json({ items: [trashEntry()], nextCursor: null }) : route(request, 'DELETE', '/api/v1/cleanup/trash/trash-1') ? json({ jobId: 'job-9' }, 202) : undefined,
        ),
        <TrashPage />,
      );
      expect(look(await screen.findByRole('button', { name: 'Delete Alpha permanently' }))).toEqual(['', iconPaths.trash]);
      fireEvent.click(screen.getByRole('button', { name: 'Delete Alpha permanently' }));
      expect(screen.getByText('Delete “Alpha” permanently? This cannot be undone.')).toBeDefined();
      expect(calls.some((c) => c.method === 'DELETE')).toBe(false);
      fireEvent.click(screen.getByRole('button', { name: 'Delete permanently' }));
      expect(await screen.findByText(/^Emptying:/)).toBeDefined();
      expect(calls.filter((c) => c.method === 'DELETE').map((c) => c.path)).toEqual(['/api/v1/cleanup/trash/trash-1']);
    });

    it('Papierkorb und Markierungen blättern per Cursor, „Load more“ nur mit nextCursor', async () => {
      const page = (cursor: string | null) =>
        cursor === null ? { items: [trashEntry()], nextCursor: 'c1' } : { items: [trashEntry({ id: 'trash-2', title: 'Beta', originalPath: '/media/movies/Beta.mkv' })], nextCursor: null };
      const { calls } = setup((request) => (route(request, 'GET', '/api/v1/cleanup/trash') ? json(page(new URL(request.url).searchParams.get('cursor'))) : undefined), <TrashPage />);
      fireEvent.click(await screen.findByRole('button', { name: 'Load more' }));
      expect(await screen.findByText('/media/movies/Beta.mkv')).toBeDefined();
      expect(screen.getByText('/media/movies/Alpha/Alpha.mkv')).toBeDefined();
      expect(screen.queryByRole('button', { name: 'Load more' })).toBeNull();
      expect(calls.map((c) => new URLSearchParams(c.search).get('cursor'))).toEqual([null, 'c1']);
      cleanup();
      const keeps = (cursor: string | null) =>
        cursor === null ? { items: [keep({ locked: true })], nextCursor: 'k1' } : { items: [keep({ id: 'keep-2', itemId: 'item-2', title: 'Beta' })], nextCursor: null };
      setup((request) => (route(request, 'GET', '/api/v1/cleanup/keeps') ? json(keeps(new URL(request.url).searchParams.get('cursor'))) : undefined), <AdminKeepsPage />);
      expect(look(await screen.findByRole('button', { name: 'Remove admin lock of Alpha' }))).toEqual(['', iconPaths.unlock]);
      fireEvent.click(await screen.findByRole('button', { name: 'Load more' }));
      expect(await screen.findByRole('link', { name: 'Beta' })).toBeDefined();
      expect(screen.getByRole('link', { name: 'Alpha' })).toBeDefined();
    });

    it('auch erledigte nur mit includeDone', async () => {
      const { calls } = setup((request) => (route(request, 'GET', '/api/v1/cleanup/trash') ? json({ items: [], nextCursor: null }) : undefined), <TrashPage />);
      fireEvent.click(await screen.findByLabelText('Also restored and purged'));
      await waitFor(() => {
        expect(calls.map((c) => new URLSearchParams(c.search).get('includeDone'))).toEqual(['false', 'true']);
      });
    });
  });
});

/** Seite samt Event-Pflege des Layouts (`AdminCleanupLayout`). */
function WithEvents({ children }: { readonly children: ReactNode }) {
  useCleanupEvents();
  return <>{children}</>;
}
