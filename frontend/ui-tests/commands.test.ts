// G-1 / G-3 (oficio UX, ola 3, equipo N; consejo, veredicto JKN): ⌘K y atajos en Recepción, del módulo real.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createElement as h } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { nextRow, recepcionCommands, recepcionShortcut } from '../src/lib/commands.ts';
import {
  CommandPalette,
  ShortcutsSheet,
  paletteKeyDown,
} from '../src/components/command-palette.tsx';

const agent = { role: 'agent' };
const admin = { role: 'admin' };
const ids = (list: readonly { id: string }[]) => list.map((c) => c.id);

test('N-2: los destinos de la barra, Configuración sólo para admin, sin la vista actual', () => {
  assert.ok(ids(recepcionCommands(admin, 'inbox', '')).includes('go.settings'));
  assert.ok(!ids(recepcionCommands(agent, 'inbox', '')).includes('go.settings'));
  assert.ok(!ids(recepcionCommands(agent, 'inbox', '')).includes('go.inbox'));
  assert.deepEqual(ids(recepcionCommands(agent, 'inbox', 'agen')), ['go.calendar', 'go.agent']);
  assert.deepEqual(ids(recepcionCommands(agent, 'inbox', 'AGÉN')), ['go.calendar', 'go.agent']);
  assert.deepEqual(recepcionCommands(null, 'inbox', ''), []);
});

test('N-4 / K-4: Hospital sólo con su URL, por su proveedor de identidad, sin PHI en la URL', () => {
  assert.deepEqual(
    ids(recepcionCommands(agent, 'inbox', '', null)).filter((id) => id.startsWith('hospital.')),
    [],
  );
  const hospital = recepcionCommands(agent, 'inbox', '', 'https://hospital.example/es').filter(
    (c) => c.href,
  );
  assert.deepEqual(ids(hospital), [
    'hospital.start',
    'hospital.agenda',
    'hospital.cash',
    'hospital.register',
  ]);
  for (const c of hospital)
    assert.match(c.href!, /^https:\/\/hospital\.example\/api\/auth\/idp\?returnTo=%2Fes/);
  assert.deepEqual(ids(recepcionCommands(agent, 'inbox', 'caja', 'https://hospital.example')), [
    'hospital.cash',
  ]);
});

test('N-5 / G-2: sin búsqueda de pacientes; ningún comando envía, firma ni cobra por sí mismo', () => {
  const all = recepcionCommands(admin, 'dashboard', '', 'https://hospital.example');
  assert.deepEqual([...new Set(all.map((c) => c.group))], ['go', 'hospital', 'help']);
  for (const c of all) assert.ok(c.run !== undefined || c.href !== undefined, c.id);
  assert.ok(all.every((c) => !/send|enviar|firm|sign|charge/i.test(c.id + (c.run ?? ''))));
  const source = readFileSync(
    new URL('../src/components/command-palette.tsx', import.meta.url),
    'utf8',
  );
  assert.doesNotMatch(source, /from '[^']*(api\/send|messages|charge)/);
});

const ev = (key: string, target: unknown, o: object = {}) =>
  ({
    key,
    metaKey: false,
    ctrlKey: false,
    altKey: false,
    repeat: false,
    isComposing: false,
    defaultPrevented: false,
    keyCode: 0,
    getModifierState: () => false,
    target,
    ...o,
  }) as unknown as KeyboardEvent;
const doc = (dialog = false) => ({ querySelector: () => (dialog ? {} : null) });
const el = (selectors: string[] = [], dialog = false) => ({
  ownerDocument: doc(dialog),
  closest: (s: string) => (selectors.some((x) => s.includes(x)) ? {} : null),
});

test('N-20…N-22: «/», j, k y ? fuera de campos; nunca dentro de uno ni con un diálogo abierto', () => {
  const page = el();
  assert.equal(recepcionShortcut(ev('/', page)), 'composer');
  assert.equal(recepcionShortcut(ev('j', page)), 'nextRow');
  assert.equal(recepcionShortcut(ev('K', page)), 'previousRow');
  assert.equal(recepcionShortcut(ev('?', page)), 'help');
  for (const key of ['/', 'j', 'k', '?']) {
    assert.equal(recepcionShortcut(ev(key, el(['textarea']))), null, `${key} en un campo`);
    assert.equal(recepcionShortcut(ev(key, el([], true))), null, `${key} con diálogo`);
    assert.equal(recepcionShortcut(ev(key, page, { repeat: true })), null);
    assert.equal(recepcionShortcut(ev(key, page, { isComposing: true })), null);
    assert.equal(
      recepcionShortcut(ev(key, page), false),
      null,
      `${key} con el interruptor apagado`,
    );
  }
  // ⌘/Ctrl+Intro sigue siendo del compositor (R37-9): el registro no lo toca.
  assert.equal(recepcionShortcut(ev('Enter', el(['textarea']), { ctrlKey: true })), null);
  assert.equal(recepcionShortcut(ev('Enter', page, { metaKey: true })), null);
});

test('N-21: j/k avanzan y retroceden por las filas', () => {
  const rows = ['a', 'b', 'c'].map((id) => ({ id, contains: (n: unknown) => n === id }));
  assert.equal(nextRow(rows, null, 1)?.id, 'a');
  assert.equal(nextRow(rows, 'a', 1)?.id, 'b');
  assert.equal(nextRow(rows, 'c', 1)?.id, 'c');
  assert.equal(nextRow(rows, 'b', -1)?.id, 'a');
});

test('defecto 23: el disparador se ve en todos los anchos, con nombre; nada sin sesión', () => {
  const me = {
    subject: 's',
    name: 'Rosa Sintética',
    role: 'agent',
    tenant: { id: 't', name: 'H', timeZone: 'America/El_Salvador', agentEnabled: true },
  };
  const html = renderToStaticMarkup(
    h(CommandPalette, { me: me as never, view: 'inbox', onNavigate: () => {} }),
  );
  const trigger = html.match(/<button[^>]*data-command-trigger[^>]*>/)?.[0] ?? '';
  assert.match(trigger, /aria-label="Buscar"/);
  // Ninguna clase que lo esconda en la base (360 px): `hidden` sólo puede ir con un prefijo de ancho.
  assert.doesNotMatch(trigger, /class="[^"]*(?<![:\w-])hidden\b/);
  assert.equal(
    renderToStaticMarkup(h(CommandPalette, { me: undefined, view: 'inbox', onNavigate: () => {} })),
    '',
  );
});

test('defecto 23: a 360 px ⌘K abre la paleta y «?» la hoja (el listener real)', () => {
  const g = globalThis as Record<string, unknown>;
  const saved = { window: g.window, document: g.document };
  // Un teléfono: ningún `min-width` casa. Si el listener volviera a mirar el ancho, aquí no abriría nada.
  g.window = {
    matchMedia: () => ({ matches: false }),
    localStorage: { getItem: () => null },
  };
  g.document = { querySelector: () => null, querySelectorAll: () => [], activeElement: null };
  try {
    const calls: string[] = [];
    const palette = {
      isOpen: () => false,
      toggle: () => calls.push('palette'),
      openSheet: () => calls.push('sheet'),
    };
    const target = { ownerDocument: g.document, closest: () => null };
    let prevented = 0;
    const key = (k: string, o: object = {}) =>
      ({
        ...ev(k, target, o),
        preventDefault: () => (prevented += 1),
      }) as unknown as KeyboardEvent;
    paletteKeyDown(key('k', { metaKey: true }), palette);
    paletteKeyDown(key('K', { ctrlKey: true }), palette);
    paletteKeyDown(key('?'), palette);
    assert.deepEqual(calls, ['palette', 'palette', 'sheet']);
    assert.equal(prevented, 3);
  } finally {
    g.window = saved.window;
    g.document = saved.document;
  }
});

test('N-5: ni la paleta ni los atajos escriben en storage salvo el interruptor', () => {
  const source = readFileSync(
    new URL('../src/components/command-palette.tsx', import.meta.url),
    'utf8',
  );
  const writes =
    source.match(/(localStorage|sessionStorage)\.(setItem|removeItem)\([^)]*\)/g) ?? [];
  assert.deepEqual(writes, [
    'localStorage.removeItem(SINGLE_KEY_STORAGE_KEY)',
    "localStorage.setItem(SINGLE_KEY_STORAGE_KEY, 'off')",
  ]);
  assert.doesNotMatch(source, /sessionStorage|document\.cookie/);
  assert.ok(typeof ShortcutsSheet === 'function');
});
