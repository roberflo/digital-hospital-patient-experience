// G-1 / G-3 (oficio UX, ola 3, equipo N) — the palette's commands and the keyboard shortcuts of Recepción.
//
// Consejo, veredicto JKN (por delegación del dueño 2026-12-08): two implementations with ONE contract and no shared
// package. The contract is copied from Hospital `frontend/web/src/lib/commands/registry.ts` at commit ab73ae44c:
//
//   Command { id, group, label, keywords?, shortcut?, href | run, when? }
//
// Here `label` is the literal Spanish text (Recepción has no i18n). A command is a DOOR, never an act: `run` names a
// view of this workspace (the same `navigate` the sidebar uses) and `href` is a Hospital page through its identity
// provider (K-4). **No command signs, sends or charges**, and the palette never searches contacts, appointments or
// payments (G-2) — nothing typed is stored anywhere.
import { nav } from '@/components/workspace-shared';
import { hospitalAgenda, hospitalOrigin, hospitalRegister } from './hospital-links';

export type CommandGroup = 'go' | 'hospital' | 'help';

export interface Command {
  readonly id: string;
  readonly group: CommandGroup;
  readonly label: string;
  readonly keywords?: readonly string[];
  readonly shortcut?: string;
  /** A Hospital page, opened in another tab. */
  readonly href?: string;
  /** A view of this workspace (`/?view=<run>`), or `shortcuts` for the sheet. */
  readonly run?: string;
}

const plain = (text: string) => text.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();

export function recepcionCommands(
  me: { readonly role: string } | null | undefined,
  view: string,
  term: string,
  hospitalUrl?: string | null,
): readonly Command[] {
  if (!me) return [];
  // The sidebar's own destinations, in its order: one list, so the two never disagree.
  const go: Command[] = nav.map(([id, label]) => ({ id: `go.${id}`, group: 'go', label, run: id }));
  // «Configuración» only for the administrator — the sidebar's own rule (`app-sidebar.tsx`).
  if (me.role === 'admin')
    go.push({ id: 'go.settings', group: 'go', label: 'Configuración', run: 'settings' });
  const origin = hospitalOrigin(hospitalUrl);
  // K-4: Hospital's pages, entered through its identity provider; Hospital authorises again.
  const hospital: Command[] = origin
    ? [
        {
          id: 'hospital.start',
          group: 'hospital',
          label: 'Su jornada en Hospital',
          keywords: ['inicio'],
          href: `${origin}/api/auth/idp?returnTo=${encodeURIComponent('/es')}`,
        },
        {
          id: 'hospital.agenda',
          group: 'hospital',
          label: 'Agenda de Hospital',
          href: hospitalAgenda(origin),
        },
        {
          id: 'hospital.cash',
          group: 'hospital',
          label: 'Cobros en Hospital',
          keywords: ['caja', 'cobrar'],
          href: `${origin}/api/auth/idp?returnTo=${encodeURIComponent('/es/commercial?section=purchases')}`,
        },
        {
          id: 'hospital.register',
          group: 'hospital',
          label: 'Registrar paciente en Hospital',
          href: hospitalRegister(origin),
        },
      ]
    : [];
  const help: Command[] = [
    { id: 'shortcuts', group: 'help', label: 'Atajos de teclado', shortcut: '?', run: 'shortcuts' },
  ];
  const needle = plain(term.trim());
  return [...go, ...hospital, ...help].filter(
    (c) =>
      c.run !== view &&
      (needle === '' ||
        [c.label, ...(c.keywords ?? [])].some((text) => plain(text).includes(needle))),
  );
}

// ── G-3 — the shortcuts (the same table and exclusions as Hospital's `lib/commands/shortcuts.ts`) ─────────────────

export type ShortcutId = 'palette' | 'help' | 'composer' | 'nextRow' | 'previousRow';

export const SHORTCUTS: readonly {
  readonly id: ShortcutId;
  readonly keys: readonly string[];
  readonly label: string;
}[] = [
  { id: 'palette', keys: ['⌘', 'K'], label: 'Ir a una vista o a Hospital' },
  { id: 'help', keys: ['?'], label: 'Esta hoja de atajos' },
  { id: 'composer', keys: ['/'], label: 'Escribir al paciente (con una conversación abierta)' },
  { id: 'nextRow', keys: ['J'], label: 'Conversación siguiente' },
  { id: 'previousRow', keys: ['K'], label: 'Conversación anterior' },
];

/** The WCAG 2.1.4 switch — the only thing stored: a boolean, never a term or a contact. */
export const SINGLE_KEY_STORAGE_KEY = 'recepcion.shortcuts.single-key';
export const OPEN_SHORTCUTS_EVENT = 'recepcion:open-shortcuts';
export const COMPOSER = 'textarea[aria-label="Mensaje al paciente"]';
export const ROW = '[data-list-row]';

const OWNS_ITS_KEYS = '[data-shortcut-scope]';
const FIELD =
  "input, textarea, select, canvas, [contenteditable]:not([contenteditable='false']), [role='textbox'], [role='combobox']";
const DIALOG = "[role='dialog'], [role='alertdialog']";

type KeyEvent = Pick<
  KeyboardEvent,
  | 'key'
  | 'metaKey'
  | 'ctrlKey'
  | 'altKey'
  | 'repeat'
  | 'isComposing'
  | 'defaultPrevented'
  | 'target'
  | 'getModifierState'
  | 'keyCode'
>;

/**
 * The key's shortcut, or null to leave the event alone: already handled, a repeat, IME, AltGr, inside a surface that
 * owns its keys, with a dialog open, any modifier (⌘/Ctrl+Intro stays the composer's own, R37-9), or from a field —
 * typing «/» in the composer writes «/». Compares `event.key`, never `event.code`. `singleKeys` is the sheet's switch
 * (WCAG 2.1.4): every shortcut here is a single key, so off means none.
 */
export function recepcionShortcut(event: KeyEvent, singleKeys = true): ShortcutId | null {
  if (!singleKeys) return null;
  if (event.defaultPrevented || event.repeat || event.isComposing || event.keyCode === 229)
    return null;
  if (event.getModifierState?.('AltGraph')) return null;
  if (event.metaKey || event.ctrlKey || event.altKey) return null;
  const target = event.target as Element | null;
  if (typeof target?.closest !== 'function') return null;
  if (target.closest(OWNS_ITS_KEYS) || target.closest(FIELD)) return null;
  if (target.ownerDocument.querySelector(DIALOG)) return null;
  if (event.key === '?') return 'help';
  if (event.key === '/') return 'composer';
  const key = event.key.toLowerCase();
  return key === 'j' ? 'nextRow' : key === 'k' ? 'previousRow' : null;
}

/** j/k: the row after (or before) the one holding the focus; the first when none does. */
export function nextRow<T extends { contains(node: unknown): boolean }>(
  rows: readonly T[],
  active: unknown,
  delta: 1 | -1,
): T | undefined {
  if (rows.length === 0) return undefined;
  const at = rows.findIndex((row) => active != null && row.contains(active));
  if (at === -1) return delta === 1 ? rows[0] : rows[rows.length - 1];
  return rows[Math.min(rows.length - 1, Math.max(0, at + delta))];
}
