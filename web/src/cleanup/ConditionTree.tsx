import { useEffect, useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { IconButton } from '../ui/IconButton';
import {
  appendChild,
  childPath,
  fieldsFor,
  newGroup,
  newLeaf,
  opsFor,
  removeNode,
  specOf,
  updateNode,
  valueKindOf,
  treeLimits,
  type ConditionVocabulary,
  type DraftGroup,
  type DraftLeaf,
  type DraftNode,
  type TreeError,
  type ValueKind,
} from './conditions';
import type { CleanupScope } from './model';

interface TreeProps {
  readonly vocabulary: ConditionVocabulary;
  readonly root: DraftGroup;
  readonly scope: CleanupScope;
  readonly onChange: (root: DraftGroup) => void;
  /** Lokale Fehler und der Pfad aus `problem.path` des Servers. */
  readonly errors: readonly TreeError[];
  /** Vorschläge je Feld (`suggestionsFor`: Genres, Tags, Collections der gewählten Bibliotheken). */
  readonly suggestions?: ReadonlyMap<string, readonly string[]>;
  /** Eine gewählte Bibliothek hat noch keine `HistoryBaselineAt` (Hinweis an Historien-Feldern, H-3). */
  readonly historyMissing?: boolean;
}

interface Context extends TreeProps {
  readonly listId: string;
  readonly total: number;
  readonly remove: (node: DraftNode, previous: DraftNode | null, parent: DraftGroup) => void;
}

const countNodes = (node: DraftNode): number => (node.kind === 'leaf' ? 1 : 1 + node.children.reduce((sum, c) => sum + countNodes(c), 0));

/**
 * Bedingungsbaum (DELETION_RULES §Bedingungen): Gruppen `and`/`or` als `fieldset`, Bedingungen mit Operator und Wert.
 * Das Hinzufügen-Menü bietet nur Felder an, die an dieser Stelle und für den Scope gültig sind. Nach dem Entfernen
 * springt der Fokus auf den vorherigen Knoten (sonst auf die Gruppe).
 */
export function ConditionTree(props: TreeProps) {
  const { t } = useTranslation();
  const listId = useId();
  const container = useRef<HTMLDivElement>(null);
  const focusAfterRemove = useRef<string | null>(null);
  useEffect(() => {
    const id = focusAfterRemove.current;
    if (id === null) return;
    focusAfterRemove.current = null;
    container.current?.querySelector<HTMLElement>(`[data-node-id="${id}"]`)?.focus();
  }, [props.root]);
  const remove = (node: DraftNode, previous: DraftNode | null, parent: DraftGroup) => {
    focusAfterRemove.current = previous?.id ?? parent.id;
    props.onChange(removeNode(props.root, node.id));
  };
  const treeError = props.errors.find((e) => e.path === '');
  const context: Context = { ...props, listId, total: countNodes(props.root), remove };
  return (
    <div ref={container} className="cleanup-tree">
      {treeError !== undefined && (
        <p className="error" role="alert">
          {t(treeError.key ?? 'errors.cleanup.rule.condition_invalid')}
        </p>
      )}
      <Group node={props.root} path="" label="" depth={1} parent={null} previous={null} context={context} />
      {[...(props.suggestions ?? new Map<string, readonly string[]>())].map(([field, values]) => (
        <datalist key={field} id={`${listId}-${field}`}>
          {values.map((value) => (
            <option key={value} value={value} />
          ))}
        </datalist>
      ))}
    </div>
  );
}

function NodeView(props: { node: DraftNode; path: string; label: string; depth: number; parent: DraftGroup; previous: DraftNode | null; context: Context }) {
  return props.node.kind === 'group' ? <Group {...props} node={props.node} /> : <Leaf {...props} node={props.node} topLevel={props.depth === 2 && props.parent.group === 'and'} />;
}

function Group({
  node,
  path,
  label,
  depth,
  parent,
  previous,
  context,
}: {
  node: DraftGroup;
  path: string;
  label: string;
  depth: number;
  parent: DraftGroup | null;
  previous: DraftNode | null;
  context: Context;
}) {
  const { t } = useTranslation();
  const [field, setField] = useState('');
  const childTopLevel = depth === 1 && node.group === 'and';
  const fields = fieldsFor(context.vocabulary, context.scope, childTopLevel);
  const full = context.total >= treeLimits(context.vocabulary).maxNodes;
  const name = label === '' ? t('admin.cleanup.tree.root') : t('admin.cleanup.tree.group', { n: label });
  const error = path === '' ? undefined : context.errors.find((e) => e.path === path);
  const add = () => {
    const spec = specOf(context.vocabulary, field || (fields[0]?.field ?? ''));
    if (spec === undefined) return;
    context.onChange(appendChild(context.root, node.id, newLeaf(context.vocabulary, spec, childTopLevel)));
  };
  return (
    <fieldset className="cleanup-group" data-node-id={node.id} tabIndex={-1}>
      <legend>{name}</legend>
      <div className="field">
        <label>
          {t('admin.cleanup.tree.combine', { group: name })}{' '}
          <select
            value={node.group}
            onChange={(e) => {
              context.onChange(updateNode(context.root, node.id, (n) => ({ ...n, group: e.target.value === 'or' ? 'or' : 'and' }) as DraftGroup));
            }}
          >
            <option value="and">{t('admin.cleanup.tree.and')}</option>
            <option value="or">{t('admin.cleanup.tree.or')}</option>
          </select>
        </label>
      </div>
      {error !== undefined && (
        <p className="error" role="alert">
          {t(error.key ?? 'errors.cleanup.rule.condition_invalid')}
        </p>
      )}
      {node.children.length === 0 && <p className="hint">{t('admin.cleanup.tree.empty')}</p>}
      <ol className="cleanup-children">
        {node.children.map((child, i) => (
          <li key={child.id}>
            <NodeView
              node={child}
              path={childPath(path, i)}
              label={label === '' ? String(i + 1) : `${label}.${String(i + 1)}`}
              depth={depth + 1}
              parent={node}
              previous={i === 0 ? null : (node.children[i - 1] ?? null)}
              context={context}
            />
          </li>
        ))}
      </ol>
      <div className="actions">
        <label>
          {t('admin.cleanup.tree.field', { group: name })}{' '}
          <select
            value={field || (fields[0]?.field ?? '')}
            onChange={(e) => {
              setField(e.target.value);
            }}
          >
            {fields.map((f) => (
              <option key={f.field} value={f.field}>
                {t(`admin.cleanup.fields.${f.field}`)}
              </option>
            ))}
          </select>
        </label>
        <button type="button" disabled={full || fields.length === 0} onClick={add}>
          {t('admin.cleanup.tree.addCondition', { group: name })}
        </button>
        {depth < treeLimits(context.vocabulary).maxDepth && (
          <button
            type="button"
            disabled={full}
            onClick={() => {
              context.onChange(appendChild(context.root, node.id, newGroup(node.group === 'and' ? 'or' : 'and')));
            }}
          >
            {t('admin.cleanup.tree.addGroup', { group: name })}
          </button>
        )}
        {parent !== null && (
          <IconButton
            icon="cross"
            tone="danger"
            tipAlign="end"
            label={t('admin.cleanup.tree.removeGroup', { n: label })}
            onClick={() => {
              context.remove(node, previous, parent);
            }}
          />
        )}
      </div>
    </fieldset>
  );
}

function Leaf({
  node,
  path,
  label,
  parent,
  previous,
  topLevel,
  context,
}: {
  node: DraftLeaf;
  path: string;
  label: string;
  parent: DraftGroup;
  previous: DraftNode | null;
  topLevel: boolean;
  context: Context;
}) {
  const { t, i18n } = useTranslation();
  const spec = specOf(context.vocabulary, node.field);
  const kind = spec === undefined ? undefined : valueKindOf(spec);
  const error = context.errors.find((e) => e.path === path);
  const errorId = useId();
  const set = (patch: Partial<DraftLeaf>) => {
    context.onChange(updateNode(context.root, node.id, (n) => ({ ...n, ...patch }) as DraftLeaf));
  };
  const invalid = (part: TreeError['part']) => (error !== undefined && (error.part === part || error.part === null) ? { 'aria-invalid': true, 'aria-describedby': errorId } : {});
  const ops = spec === undefined ? [node.op] : [...new Set([...opsFor(spec, topLevel), node.op])];
  const valueLabel = t('admin.cleanup.tree.value', { n: label });
  const help = `admin.cleanup.help.${node.field}`;
  return (
    <div className="cleanup-condition" role="group" aria-label={t('admin.cleanup.tree.condition', { n: label })} data-node-id={node.id} tabIndex={-1}>
      <span className="cleanup-field" {...invalid('field')}>
        {t(`admin.cleanup.fields.${node.field}`, { defaultValue: node.field })}
      </span>
      <select
        aria-label={t('admin.cleanup.tree.op', { n: label })}
        value={node.op}
        {...invalid('op')}
        onChange={(e) => {
          set({ op: e.target.value });
        }}
      >
        {ops.map((op) => (
          <option key={op} value={op}>
            {t(`admin.cleanup.ops.${op}`, { defaultValue: op })}
          </option>
        ))}
      </select>
      {node.op !== 'never' && kind !== undefined && <ValueInput vocabulary={context.vocabulary} leaf={node} kind={kind} label={valueLabel} listId={context.suggestions?.has(node.field) === true ? `${context.listId}-${node.field}` : undefined} invalid={invalid('value')} onChange={(value) => { set({ value }); }} />}
      <IconButton
        icon="cross"
        tone="danger"
        tipAlign="end"
        label={t('admin.cleanup.tree.removeCondition', { n: label })}
        onClick={() => {
          context.remove(node, previous, parent);
        }}
      />
      {i18n.exists(help) && <p className="hint">{t(help)}</p>}
      {context.historyMissing === true && spec?.history === true && <p className="hint">{t('admin.cleanup.tree.historyMissing')}</p>}
      {error !== undefined && (
        <p id={errorId} className="error" role="alert">
          {t(error.key ?? 'errors.cleanup.rule.condition_invalid')}
        </p>
      )}
    </div>
  );
}

function ValueInput({
  vocabulary,
  leaf,
  kind,
  label,
  listId,
  invalid,
  onChange,
}: {
  vocabulary: ConditionVocabulary;
  leaf: DraftLeaf;
  kind: ValueKind;
  label: string;
  listId: string | undefined;
  invalid: object;
  onChange: (value: string) => void;
}) {
  const { t } = useTranslation();
  const select = (values: readonly string[], text: (v: string) => string) => (
    <select aria-label={label} value={leaf.value} {...invalid} onChange={(e) => { onChange(e.target.value); }}>
      {values.map((v) => (
        <option key={v} value={v}>
          {text(v)}
        </option>
      ))}
    </select>
  );
  switch (kind) {
    case 'number':
      return (
        <input
          type="number"
          aria-label={label}
          min={0}
          max={treeLimits(vocabulary).maxNumber}
          step="any"
          value={leaf.value}
          {...invalid}
          onChange={(e) => {
            onChange(e.target.value);
          }}
        />
      );
    case 'bool':
      return select(['true', 'false'], (v) => t(`admin.cleanup.tree.${v === 'true' ? 'yes' : 'no'}`));
    case 'watchedBy':
      return select(vocabulary.watchedByValues, (v) => t(`admin.cleanup.watchedBy.${v}`));
    case 'resolution':
      return select(vocabulary.resolutions, (v) => (v === 'sd' ? t('admin.cleanup.tree.sd') : v));
    case 'stringList':
      return (
        <input
          type="text"
          aria-label={label}
          {...(listId === undefined ? {} : { list: listId })}
          value={leaf.value}
          {...invalid}
          onChange={(e) => {
            onChange(e.target.value);
          }}
        />
      );
  }
}
