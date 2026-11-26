import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  defaultInboxFilters,
  filtersActive,
  fromView,
  inboxQuery,
  sameFilters,
} from '../src/lib/inbox-filters.ts';

// MR-18: el filtro de modo (personas/agente) lo resuelve el servidor, no la página cargada.
test('the attention mode travels as status=', () => {
  const query = inboxQuery({ ...defaultInboxFilters, mode: 'human' }, 2);
  assert.equal(query.get('status'), 'human');
  assert.equal(query.get('state'), 'open');
  assert.equal(query.get('page'), '2');
  assert.equal(inboxQuery(defaultInboxFilters, 1).has('status'), false);
});
test('empty secondary filters are not sent and a label is trimmed', () => {
  const query = inboxQuery({ ...defaultInboxFilters, state: '', label: '  cita ' }, 1);
  assert.equal(query.has('state'), false);
  assert.equal(query.has('channelId'), false);
  assert.equal(query.get('label'), 'cita');
});
test('only a departure from the default view counts as filtering', () => {
  assert.equal(filtersActive(defaultInboxFilters, ''), false);
  assert.equal(filtersActive({ ...defaultInboxFilters, mode: 'agent' }, ''), true);
  assert.equal(filtersActive({ ...defaultInboxFilters, label: ' ' }, ''), false);
  assert.equal(filtersActive(defaultInboxFilters, 'Ana'), true);
});
// MR-57: the saved-view selector names a view only while the filters are that view.
test('a saved view is current until any filter departs from it', () => {
  const stored = {
    state: 'pending',
    assignment: 'all',
    channelId: '',
    priority: '',
    label: 'cita',
    mode: 'all',
  };
  const current = fromView(stored);
  assert.equal(sameFilters(fromView(stored), current), true);
  assert.equal(sameFilters(fromView(stored), { ...current, priority: 'high' }), false);
  // A view stored without a state is «all states», as the API's ViewFilters default says.
  assert.equal(fromView({}).state, '');
  assert.equal(sameFilters(fromView({}), defaultInboxFilters), false);
});
// R37-7 (docs/ux-ola37.md): the inbox reads who attends from its address, with the name it sends the server.
test('the inbox reads status= from its address and ignores anything else', async () => {
  const { modeFromUrl } = await import('../src/lib/inbox-filters.ts');
  assert.equal(modeFromUrl('?view=inbox&status=human'), 'human');
  assert.equal(modeFromUrl('?view=inbox&status=agent'), 'agent');
  assert.equal(modeFromUrl('?view=inbox&status=resolved'), null);
  assert.equal(modeFromUrl('?view=inbox'), null);
});
// RB-2 (docs/backend-ola37.md): «Necesitan respuesta» comes from the address only as needsReply=true.
test('the inbox reads needsReply= from its address', async () => {
  const { needsReplyFromUrl } = await import('../src/lib/inbox-filters.ts');
  assert.equal(needsReplyFromUrl('?view=inbox&needsReply=true'), true);
  assert.equal(needsReplyFromUrl('?view=inbox&needsReply=1'), false);
  assert.equal(needsReplyFromUrl('?view=inbox'), false);
});
