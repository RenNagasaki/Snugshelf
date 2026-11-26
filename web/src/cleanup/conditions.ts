import type { CleanupConditionNode, CleanupScope } from './model';

/*
 * Vokabular des Bedingungsbaums ohne API-Quelle (Befund Nachzug: `GET /cleanup/rules/vocabulary`). Wörtlich nach
 * `Core/Cleanup/CleanupConditions.cs` (Felder, Operatoren, Wertarten, Grenzen) und `CleanupRuleService.CheckConditions`
 * (oberste `and`-Ebene, `hasNewerVersion` nur bei Scope `mediaVersion`). Neue Werte dort und hier nachtragen.
 */

export type ValueKind = 'number' | 'bool' | 'watchedBy' | 'resolution' | 'stringList';

export interface FieldSpec {
  readonly field: string;
  readonly ops: readonly string[];
  readonly kind: ValueKind;
}

export const conditionFields: readonly FieldSpec[] = [
  { field: 'addedDaysAgo', ops: ['>', '<'], kind: 'number' },
  { field: 'lastPlayedDaysAgo', ops: ['>', '<', 'never'], kind: 'number' },
  { field: 'watchedBy', ops: ['='], kind: 'watchedBy' },
  { field: 'watchedDaysAgo', ops: ['>'], kind: 'number' },
  { field: 'playCount', ops: ['=', '<', '>'], kind: 'number' },
  { field: 'rating', ops: ['<', '>'], kind: 'number' },
  { field: 'userRating', ops: ['<', '>'], kind: 'number' },
  { field: 'releaseYear', ops: ['<', '>'], kind: 'number' },
  { field: 'resolution', ops: ['=', '>'], kind: 'resolution' },
  { field: 'sizeGb', ops: ['>', '<'], kind: 'number' },
  { field: 'hasNewerVersion', ops: ['='], kind: 'bool' },
  { field: 'diskFreePercent', ops: ['<'], kind: 'number' },
  { field: 'genre', ops: ['in', 'notIn'], kind: 'stringList' },
  { field: 'tag', ops: ['in', 'notIn'], kind: 'stringList' },
  { field: 'collection', ops: ['in', 'notIn'], kind: 'stringList' },
  { field: 'inArrMonitored', ops: ['='], kind: 'bool' },
];

export const watchedByValues = ['allUsers', 'anyUser', 'noUser'] as const;
export const resolutions = ['2160p', '1080p', '720p', '480p', 'sd'] as const;

/** Historien-Felder: scharf erst nach `HistoryBaselineAt` jeder Bibliothek (D19, `CleanupConditionFields.History`). */
export const historyFields: ReadonlySet<string> = new Set(['lastPlayedDaysAgo', 'watchedBy', 'watchedDaysAgo', 'playCount']);

export const treeLimits = { maxDepth: 5, maxNodes: 100, maxListValues: 100, maxStringLength: 200, maxNumber: 1_000_000 } as const;

export const specOf = (field: string): FieldSpec | undefined => conditionFields.find((f) => f.field === field);

/** Nur auf der obersten `and`-Ebene (`CleanupRuleService.FindMisplaced`): Auslöser `diskFreePercent`, Ausschluss `tag`/`collection` mit `notIn`. */
export function isTopLevelOnly(field: string, op: string): boolean {
  return field === 'diskFreePercent' || (op === 'notIn' && (field === 'tag' || field === 'collection'));
}

/** Operatoren eines Felds an dieser Stelle des Baums. */
export function opsFor(spec: FieldSpec, topLevel: boolean): string[] {
  return spec.ops.filter((op) => topLevel || !isTopLevelOnly(spec.field, op));
}

/** Felder fürs Hinzufügen-Menü: ohne Operator an dieser Stelle oder mit unpassendem Scope fehlen sie ganz. */
export function fieldsFor(scope: CleanupScope, topLevel: boolean): FieldSpec[] {
  return conditionFields.filter((spec) => (spec.field !== 'hasNewerVersion' || scope === 'mediaVersion') && opsFor(spec, topLevel).length > 0);
}

// ---- Entwurf im Formular ----

export interface DraftLeaf {
  readonly kind: 'leaf';
  readonly id: string;
  readonly field: string;
  readonly op: string;
  /** Eingabe als Text: Zahl, `true`/`false`, fester Wert oder kommagetrennte Liste. */
  readonly value: string;
}

export interface DraftGroup {
  readonly kind: 'group';
  readonly id: string;
  readonly group: 'and' | 'or';
  readonly children: readonly DraftNode[];
}

export type DraftNode = DraftLeaf | DraftGroup;

let nextId = 0;
export const newNodeId = () => `n${String(++nextId)}`;

export function newLeaf(spec: FieldSpec, topLevel: boolean): DraftLeaf {
  const op = opsFor(spec, topLevel)[0] ?? spec.ops[0] ?? '=';
  const value = spec.kind === 'bool' ? 'true' : spec.kind === 'watchedBy' ? 'allUsers' : spec.kind === 'resolution' ? '2160p' : '';
  return { kind: 'leaf', id: newNodeId(), field: spec.field, op, value };
}

export const newGroup = (group: 'and' | 'or' = 'and'): DraftGroup => ({ kind: 'group', id: newNodeId(), group, children: [] });

function valueText(value: unknown): string {
  if (Array.isArray(value)) return value.filter((v): v is string => typeof v === 'string').join(', ');
  if (typeof value === 'number' || typeof value === 'boolean' || typeof value === 'string') return String(value);
  return '';
}

/** Baum der API → Entwurf. Die Wurzel ist im Editor immer eine Gruppe; eine einzelne Bedingung wird zur `and`-Gruppe. */
export function draftTree(node: CleanupConditionNode | null | undefined): DraftGroup {
  const convert = (n: CleanupConditionNode): DraftNode =>
    n.group != null
      ? { kind: 'group', id: newNodeId(), group: n.group === 'or' ? 'or' : 'and', children: (n.children ?? []).map(convert) }
      : { kind: 'leaf', id: newNodeId(), field: n.field ?? '', op: n.op ?? '', value: valueText(n.value) };
  if (node == null || (node.group == null && node.field == null)) return newGroup();
  const root = convert(node);
  return root.kind === 'group' ? root : { ...newGroup(), children: [root] };
}

export const splitList = (text: string) =>
  text
    .split(',')
    .map((v) => v.trim())
    .filter((v) => v !== '');

function leafValue(leaf: DraftLeaf): unknown {
  if (leaf.op === 'never') return undefined;
  const kind = specOf(leaf.field)?.kind;
  if (kind === 'number') return leaf.value.trim() === '' ? Number.NaN : Number(leaf.value);
  if (kind === 'bool') return leaf.value === 'true';
  if (kind === 'stringList') return splitList(leaf.value);
  return leaf.value;
}

/** Entwurf → Baum der API (`value` fehlt bei `never`). */
export function toConditionNode(node: DraftNode): CleanupConditionNode {
  if (node.kind === 'group') return { group: node.group, children: node.children.map(toConditionNode) };
  const value = leafValue(node);
  return value === undefined ? { field: node.field, op: node.op } : { field: node.field, op: node.op, value };
}

/** Vergleichsform eines Baums (feste Schlüsselreihenfolge, ohne `value` = `null`), für „geändert?“. */
export function canonicalTree(node: CleanupConditionNode | null | undefined): string {
  const walk = (n: CleanupConditionNode): unknown =>
    n.group != null ? { group: n.group, children: (n.children ?? []).map(walk) } : n.value == null ? { field: n.field, op: n.op } : { field: n.field, op: n.op, value: n.value };
  return JSON.stringify(node == null ? { group: 'and', children: [] } : walk(node));
}

export const childPath = (parent: string, index: number) => (parent === '' ? `children[${String(index)}]` : `${parent}.children[${String(index)}]`);

export const usesField = (node: DraftNode, field: string): boolean =>
  node.kind === 'leaf' ? node.field === field : node.children.some((c) => usesField(c, field));

export const usesHistory = (node: DraftNode): boolean => (node.kind === 'leaf' ? historyFields.has(node.field) : node.children.some(usesHistory));

/** Fehler im Baum: Knoten-Pfad wie der Server (`children[1]`), `part` = markiertes Teil, `""` = ganzer Baum. */
export interface TreeError {
  readonly path: string;
  readonly part: 'field' | 'op' | 'value' | null;
  /** Textschlüssel (`admin.cleanup.tree.invalid.*`) oder `null` = Fehler des Servers (`errors.cleanup.rule.condition_invalid`). */
  readonly key: string | null;
}

/** Pfad aus `problem.path` des Servers → Knoten und Teil. */
export function treeErrorFromPath(path: string): TreeError {
  const match = /^(?:(.*)\.)?(field|op|value|group)$/.exec(path);
  if (match === null) return { path, part: null, key: null };
  const part = match[2] === 'group' ? null : (match[2] as 'field' | 'op' | 'value');
  return { path: match[1] ?? '', part, key: null };
}

function validValue(leaf: DraftLeaf, kind: ValueKind): boolean {
  if (leaf.op === 'never') return true;
  switch (kind) {
    case 'number': {
      if (leaf.value.trim() === '') return false;
      const n = Number(leaf.value);
      return Number.isFinite(n) && n >= 0 && n <= treeLimits.maxNumber;
    }
    case 'bool':
      return leaf.value === 'true' || leaf.value === 'false';
    case 'watchedBy':
      return (watchedByValues as readonly string[]).includes(leaf.value);
    case 'resolution':
      return (resolutions as readonly string[]).includes(leaf.value);
    case 'stringList': {
      const values = splitList(leaf.value);
      return values.length > 0 && values.length <= treeLimits.maxListValues && values.every((v) => v.length <= treeLimits.maxStringLength);
    }
  }
}

/** Prüft den Entwurf wie der Server (Grenzen, Felder, Operatoren je Stelle, Werte, Scope). Erster Fehler zuerst. */
export function validateTree(root: DraftGroup, scope: CleanupScope): TreeError[] {
  const errors: TreeError[] = [];
  let count = 0;
  const walk = (node: DraftNode, path: string, depth: number, topLevel: boolean) => {
    count++;
    if (depth > treeLimits.maxDepth) {
      errors.push({ path, part: null, key: 'admin.cleanup.tree.invalid.depth' });
      return;
    }
    if (node.kind === 'group') {
      node.children.forEach((child, i) => {
        walk(child, childPath(path, i), depth + 1, depth === 1 && node.group === 'and');
      });
      return;
    }
    const spec = specOf(node.field);
    if (spec === undefined || (spec.field === 'hasNewerVersion' && scope !== 'mediaVersion')) {
      errors.push({ path, part: 'field', key: 'admin.cleanup.tree.invalid.field' });
      return;
    }
    if (!opsFor(spec, topLevel).includes(node.op)) {
      errors.push({ path, part: 'op', key: isTopLevelOnly(node.field, node.op) ? 'admin.cleanup.tree.invalid.topLevel' : 'admin.cleanup.tree.invalid.op' });
      return;
    }
    if (!validValue(node, spec.kind)) errors.push({ path, part: 'value', key: `admin.cleanup.tree.invalid.${spec.kind}` });
  };
  walk(root, '', 1, false);
  if (count > treeLimits.maxNodes) errors.unshift({ path: '', part: null, key: 'admin.cleanup.tree.invalid.nodes' });
  return errors;
}

// ---- Änderungen am Entwurf (rein, für die Komponente und Tests) ----

function mapNode(node: DraftNode, id: string, fn: (n: DraftNode) => DraftNode | null): DraftNode | null {
  if (node.id === id) return fn(node);
  if (node.kind === 'leaf') return node;
  const children = node.children.map((c) => mapNode(c, id, fn)).filter((c): c is DraftNode => c !== null);
  return { ...node, children };
}

export function updateNode(root: DraftGroup, id: string, fn: (n: DraftNode) => DraftNode): DraftGroup {
  return mapNode(root, id, fn) as DraftGroup;
}

export function removeNode(root: DraftGroup, id: string): DraftGroup {
  return mapNode(root, id, () => null) as DraftGroup;
}

export function appendChild(root: DraftGroup, groupId: string, child: DraftNode): DraftGroup {
  return updateNode(root, groupId, (n) => (n.kind === 'group' ? { ...n, children: [...n.children, child] } : n));
}
