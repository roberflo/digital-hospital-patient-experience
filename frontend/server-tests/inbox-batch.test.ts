import { test } from 'node:test';
import assert from 'node:assert/strict';
import { applyState, resolvedLine, splitResolvable, type BatchRow } from '../src/lib/inbox-batch.ts';
import { FACTORY_VIEWS, defaultInboxFilters, inboxQuery, sameFilters } from '../src/lib/inbox-filters.ts';

// D2-13 (decidida por el consejo … por delegación del dueño 2026-12-08) — «Resolver N» en lote. Datos sintéticos.
const row = (id: string, over: Partial<BatchRow> = {}): BatchRow => ({
  id,
  revision: 3,
  unreadCount: 0,
  lastInboundAt: '2026-12-09T10:00:00Z',
  seenInboundAt: '2026-12-09T10:00:00Z',
  ...over,
});

test('what is read is resolved; an unread inbound message holds a conversation open', () => {
  const { resolvable, held } = splitResolvable([row('a'), row('b', { unreadCount: 2 }), row('c')]);
  assert.deepEqual(resolvable.map((r) => r.id), ['a', 'c']);
  assert.deepEqual(held.map((r) => r.id), ['b']);
});

test('an inbound message that arrived after the person ticked the row holds it too', () => {
  const { resolvable, held } = splitResolvable([
    row('a', { lastInboundAt: '2026-12-09T10:05:00Z' }),
    row('b', { lastInboundAt: null, seenInboundAt: null }),
  ]);
  assert.deepEqual(held.map((r) => r.id), ['a']);
  assert.deepEqual(resolvable.map((r) => r.id), ['b']);
});

test('one call per conversation, in series, with each own revision', async () => {
  const calls: string[] = [];
  const outcome = await applyState(
    [{ id: 'a', revision: 3 }, { id: 'b', revision: 7 }],
    'resolved',
    async (id, state, revision) => {
      calls.push(`${id}:${state}:${revision}`);
      return { revision: revision + 1 };
    },
  );
  assert.deepEqual(calls, ['a:resolved:3', 'b:resolved:7']);
  assert.deepEqual(outcome, { done: [{ id: 'a', revision: 4 }, { id: 'b', revision: 8 }], failed: [] });
});

test('a failure does not stop the rest, and is named by id', async () => {
  const outcome = await applyState(
    [{ id: 'a', revision: 1 }, { id: 'b', revision: 1 }, { id: 'c', revision: 1 }],
    'resolved',
    async (id) => {
      if (id === 'b') throw new Error('conflict');
    },
  );
  assert.deepEqual(outcome.failed, ['b']);
  assert.deepEqual(outcome.done.map((d) => d.id), ['a', 'c']);
  // No revision answered: the next one is the next number.
  assert.equal(outcome.done[0]!.revision, 2);
});

test('undo reopens exactly what was resolved, with the revision the resolve left', async () => {
  const resolved = await applyState([{ id: 'a', revision: 3 }], 'resolved', async (_i, _s, r) => ({ revision: r + 1 }));
  const calls: string[] = [];
  await applyState(resolved.done, 'open', async (id, state, revision) => {
    calls.push(`${id}:${state}:${revision}`);
  });
  assert.deepEqual(calls, ['a:open:4']);
});

test('the notice says how many were resolved, how many stayed and why', () => {
  assert.equal(resolvedLine(10, 0, 0), '10 conversaciones resueltas');
  assert.equal(resolvedLine(1, 0, 0), '1 conversación resuelta');
  assert.equal(resolvedLine(8, 2, 0), '8 conversaciones resueltas · 2 quedaron abiertas porque tienen mensajes sin leer');
  assert.equal(resolvedLine(4, 1, 1), '4 conversaciones resueltas · 1 quedó abierta porque tiene mensajes sin leer · 1 no se pudo resolver');
});

test('two factory views — «Mías abiertas» and «Sin asignar» — are filters, never stored rows', () => {
  assert.deepEqual(FACTORY_VIEWS.map((v) => v.name), ['Mías abiertas', 'Sin asignar']);
  const [mine, unassigned] = FACTORY_VIEWS;
  assert.equal(inboxQuery(mine!.filters, 1).get('assignment'), 'mine');
  assert.equal(inboxQuery(mine!.filters, 1).get('state'), 'open');
  assert.equal(inboxQuery(unassigned!.filters, 1).get('assignment'), 'unassigned');
  assert.equal(sameFilters(mine!.filters, defaultInboxFilters), false);
  assert.ok(FACTORY_VIEWS.every((v) => v.id.startsWith('factory:')), 'their ids never collide with a stored view');
});
