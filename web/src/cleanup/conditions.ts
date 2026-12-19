import type { components } from '../api/schema.gen';
import { toNumber, type CleanupConditionNode, type CleanupScope } from './model';

/*
 * Vokabular des Bedingungsbaums aus `GET /cleanup/rules/vocabulary` (Server: `CleanupConditions.Vocabulary`, dieselbe
 * Tabelle wie die Prüfung). Hier stehen keine Felder, Operatoren oder Grenzen, nur die Logik darüber.
 */

export type ConditionVocabulary = components['schemas']['CleanupVocabulary'];
export type FieldSpec = components['schemas']['CleanupFieldVocabulary'];

/** Wertarten, die der Editor kennt. Eine neue Art des Servers zeigt nur Feld und Operator. */
export type ValueKind = 'number' | 'bool' | 'watchedBy' | 'resolution' | 'stringList';
const valueKinds: readonly string[] = ['number', 'bool', 'watchedBy', 'resolution', 'stringList'];
export const valueKindOf = (spec: FieldSpec): ValueKind | undefined => (valueKinds.includes(spec.valueKind) ? (spec.valueKind as ValueKind) : undefined);

export interface TreeLimits {
  readonly maxDepth: number;
  readonly maxNodes: number;
  readonly maxListValues: number;
  readonly maxStringLength: number;
  readonly maxNumber: number;
}

/** Grenzen als Zahlen (`int32` kommt im Schema als `number | string`). */
export function treeLimits(vocabulary: ConditionVocabulary): TreeLimits {
  const l = vocabulary.limits;
  return {
    maxDepth: toNumber(l.maxDepth),
    maxNodes: toNumber(l.maxNodes),
    maxListValues: toNumber(l.maxListValues),
    maxStringLength: toNumber(l.maxStringLength),
    maxNumber: toNumber(l.maxNumber),
  };
}

export const specOf = (vocabulary: ConditionVocabulary, field: string): FieldSpec | undefined => vocabulary.fields.find((f) => f.field === field);

/** Nur auf der obersten `and`-Ebene (`CleanupRuleService.FindMisplaced`), laut `topLevelOnly` des Felds. */
export const isTopLevelOnly = (spec: FieldSpec | undefined, op: string): boolean => spec?.topLevelOnly.includes(op) === true;

/** Operatoren eines Felds an dieser Stelle des Baums. */
export function opsFor(spec: FieldSpec, topLevel: boolean): string[] {
  return spec.ops.filter((op) => topLevel || !isTopLevelOnly(spec, op));
}

export const allowedIn = (spec: FieldSpec, scope: CleanupScope): boolean => spec.scopes == null || spec.scopes.includes(scope);

/** Felder fürs Hinzufügen-Menü: ohne Operator an dieser Stelle oder mit unpassendem Scope fehlen sie ganz. */
export function fieldsFor(vocabulary: ConditionVocabulary, scope: CleanupScope, topLevel: boolean): FieldSpec[] {
  return vocabulary.fields.filter((spec) => allowedIn(spec, scope) && opsFor(spec, topLevel).length > 0);
}

/** Vorschläge je Feld aus `GET /items/facets` (eine Antwort je Bibliothek): die Liste, die `facet` des Felds nennt, vereinigt und sortiert. */
export function suggestionsFor(vocabulary: ConditionVocabulary, facets: readonly object[]): ReadonlyMap<string, readonly string[]> {
  const result = new Map<string, readonly string[]>();
  for (const spec of vocabulary.fields) {
    const facet = spec.facet;
    if (facet == null) continue;
    const values = facets.flatMap((f) => {
      const list: unknown = (f as Record<string, unknown>)[facet];
      return Array.isArray(list) ? list.map((entry: unknown) => (entry as { value?: unknown }).value).filter((v): v is string => typeof v === 'string') : [];
    });
    result.set(spec.field, [...new Set(values)].sort());
  }
  return result;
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

export function newLeaf(vocabulary: ConditionVocabulary, spec: FieldSpec, topLevel: boolean): DraftLeaf {
  const op = opsFor(spec, topLevel)[0] ?? spec.ops[0] ?? '=';
  const kind = valueKindOf(spec);
  const value =
    kind === 'bool' ? 'true' : kind === 'watchedBy' ? (vocabulary.watchedByValues[0] ?? '') : kind === 'resolution' ? (vocabulary.resolutions[0] ?? '') : '';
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

function leafValue(vocabulary: ConditionVocabulary, leaf: DraftLeaf): unknown {
  if (leaf.op === 'never') return undefined;
  const spec = specOf(vocabulary, leaf.field);
  const kind = spec === undefined ? undefined : valueKindOf(spec);
  if (kind === 'number') return leaf.value.trim() === '' ? Number.NaN : Number(leaf.value);
  if (kind === 'bool') return leaf.value === 'true';
  if (kind === 'stringList') return splitList(leaf.value);
  return leaf.value;
}

/** Entwurf → Baum der API (`value` fehlt bei `never`). */
export function toConditionNode(vocabulary: ConditionVocabulary, node: DraftNode): CleanupConditionNode {
  if (node.kind === 'group') return { group: node.group, children: node.children.map((c) => toConditionNode(vocabulary, c)) };
  const value = leafValue(vocabulary, node);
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

function validValue(vocabulary: ConditionVocabulary, leaf: DraftLeaf, kind: ValueKind | undefined): boolean {
  const limits = treeLimits(vocabulary);
  if (leaf.op === 'never' || kind === undefined) return true;
  switch (kind) {
    case 'number': {
      if (leaf.value.trim() === '') return false;
      const n = Number(leaf.value);
      return Number.isFinite(n) && n >= 0 && n <= limits.maxNumber;
    }
    case 'bool':
      return leaf.value === 'true' || leaf.value === 'false';
    case 'watchedBy':
      return vocabulary.watchedByValues.includes(leaf.value);
    case 'resolution':
      return vocabulary.resolutions.includes(leaf.value);
    case 'stringList': {
      const values = splitList(leaf.value);
      return values.length > 0 && values.length <= limits.maxListValues && values.every((v) => v.length <= limits.maxStringLength);
    }
  }
}

/** Prüft den Entwurf wie der Server (Grenzen, Felder, Operatoren je Stelle, Werte, Scope). Erster Fehler zuerst. */
export function validateTree(vocabulary: ConditionVocabulary, root: DraftGroup, scope: CleanupScope): TreeError[] {
  const limits = treeLimits(vocabulary);
  const errors: TreeError[] = [];
  let count = 0;
  const walk = (node: DraftNode, path: string, depth: number, topLevel: boolean) => {
    count++;
    if (depth > limits.maxDepth) {
      errors.push({ path, part: null, key: 'admin.cleanup.tree.invalid.depth' });
      return;
    }
    if (node.kind === 'group') {
      node.children.forEach((child, i) => {
        walk(child, childPath(path, i), depth + 1, depth === 1 && node.group === 'and');
      });
      return;
    }
    const spec = specOf(vocabulary, node.field);
    if (spec === undefined || !allowedIn(spec, scope)) {
      errors.push({ path, part: 'field', key: 'admin.cleanup.tree.invalid.field' });
      return;
    }
    if (!opsFor(spec, topLevel).includes(node.op)) {
      errors.push({ path, part: 'op', key: isTopLevelOnly(spec, node.op) ? 'admin.cleanup.tree.invalid.topLevel' : 'admin.cleanup.tree.invalid.op' });
      return;
    }
    const kind = valueKindOf(spec);
    if (!validValue(vocabulary, node, kind)) errors.push({ path, part: 'value', key: `admin.cleanup.tree.invalid.${kind ?? 'value'}` });
  };
  walk(root, '', 1, false);
  if (count > limits.maxNodes) errors.unshift({ path: '', part: null, key: 'admin.cleanup.tree.invalid.nodes' });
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
