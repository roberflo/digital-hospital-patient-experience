// docs/ux-ola37.md: lo que la bandeja ofrece, leído del marcado real de cada componente.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createElement as h, type ReactElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { SWRConfig } from 'swr';
import { ChatPanel, draftAfterSend, sendsOnKey } from '../src/components/chat-panel.tsx';
import { PatientAppointments } from '../src/components/patient-appointments.tsx';
import { DashboardView } from '../src/components/dashboard-view.tsx';
import { InboxView, listStatus } from '../src/components/inbox-view.tsx';
import { FirstSteps } from '../src/components/first-steps.tsx';
import { SkipLink } from '../src/components/workspace.tsx';

const tenant = {
  id: 't-1',
  name: 'Hospital Sintético',
  timeZone: 'America/El_Salvador',
  agentEnabled: true,
};
const me = (role = 'agent') => ({ subject: 'sub-1', name: 'Rosa Sintética', role, tenant });
const contact = { id: 'k-1', name: 'Paciente Sintético', phone: '50370000000', patientId: 'p-1' };
const message = (o: object) => ({
  id: 'm-1',
  sender: 'patient',
  body: 'Hola',
  type: 'text',
  status: 'received',
  createdAt: '2026-10-25T10:00:00Z',
  receivedAt: '2026-10-25T10:00:00Z',
  ...o,
});
const wrap = (el: ReactElement, fallback: Record<string, unknown> = {}) =>
  renderToStaticMarkup(h(SWRConfig, { value: { fallback, provider: () => new Map() } }, el));
function chatPanel({
  messages = [] as object[],
  conversation = {} as object,
  sendBlock = null as object | null,
  role = 'agent',
} = {}) {
  const chat = {
    unreadCount: 0,
    sendBlock,
    agentBlock: null,
    handoff: null,
    contact,
    channel: { id: 'ch-1', name: 'WhatsApp' },
    conversation: { id: 'c-1', status: 'human', state: 'open', revision: 3, ...conversation },
  };
  return wrap(
    h(ChatPanel, { chat, me: me(role), onClose() {}, refresh() {} } as unknown as Parameters<
      typeof ChatPanel
    >[0]),
    { '/conversations/c-1/messages': messages },
  );
}
const button = (html: string, name: string) =>
  new RegExp(`<button[^>]*>(?:(?!</button>).)*${name}`).exec(html)?.[0] ?? '';

test('R37_2_the_draft_is_emptied_only_when_the_message_went_out', () => {
  assert.equal(draftAfterSend('Le confirmo', 'sent'), '');
  assert.equal(draftAfterSend('Le confirmo', 'failed'), 'Le confirmo');
  assert.equal(draftAfterSend('Le confirmo', 'uncertain'), 'Le confirmo');
});
test('R37_2_a_failed_text_of_the_team_offers_retry_and_a_sent_one_does_not', () => {
  const failed = chatPanel({ messages: [message({ sender: 'human', status: 'failed' })] });
  assert.ok(button(failed, 'Reintentar'), 'burbuja fallida');
  const sent = chatPanel({ messages: [message({ sender: 'human', status: 'sent' })] });
  assert.ok(!button(sent, 'Reintentar'), 'burbuja enviada');
});

const windowBlock = { code: 'window', reason: 'Ventana de 24 horas cerrada.' };
test('R37_3_a_closed_window_offers_call_note_and_snooze_instead_of_a_dead_end', () => {
  const html = chatPanel({ sendBlock: windowBlock });
  const alert = html.slice(html.indexOf('Ventana de 24 horas cerrada.'));
  assert.match(alert, /href="tel:\+50370000000"/);
  assert.ok(button(alert, 'Nota interna'), 'nota interna en el aviso');
  assert.ok(button(alert, 'Posponer 1 día'), 'posponer en el aviso');
  assert.ok(!/plantilla/i.test(button(alert, 'Enviar plantilla')), 'sin envío de plantillas');
});

test('R37_4_a_linked_contact_can_book_from_the_conversation', () => {
  const html = wrap(h(PatientAppointments, { contact, me: me() } as never));
  assert.ok(button(html, 'Nueva cita'), 'Nueva cita en Citas en Hospital');
  const unlinked = wrap(
    h(PatientAppointments, { contact: { ...contact, patientId: undefined }, me: me() } as never),
  );
  assert.ok(!button(unlinked, 'Nueva cita'), 'sin expediente no hay cita');
});

test('R37_5_a_file_bubble_names_its_file', () => {
  const html = chatPanel({
    messages: [
      message({ type: 'document', body: '', mediaId: 'md-1', mediaName: 'laboratorio.pdf' }),
    ],
  });
  assert.ok(html.includes('laboratorio.pdf'));
});

test('R37_6_a_failed_read_without_data_is_an_error_not_a_spinner', () => {
  assert.equal(listStatus(undefined, new Error('x')), 'error');
  assert.equal(listStatus(undefined, undefined), 'loading');
  assert.equal(listStatus([], new Error('x')), 'ready', 'con datos, el error no los oculta');
});

test('R37_7_waiting_for_the_team_opens_the_inbox_filtered_by_people', () => {
  const html = renderToStaticMarkup(h(DashboardView, { stats: { human: 2 }, onNavigate() {} }));
  const card = /<a[^>]*href="([^"]*)"(?:(?!<\/a>).)*Esperando a tu equipo/.exec(html);
  assert.equal(card?.[1].replaceAll('&amp;', '&'), '/?view=inbox&status=human');
});

test('R37_8_the_chat_header_resolves_and_a_resolved_one_does_not_offer_it', () => {
  assert.ok(button(chatPanel(), 'Resolver'));
  assert.ok(!button(chatPanel({ conversation: { state: 'resolved' } }), 'Resolver'));
});

test('R37_9_cmd_or_ctrl_enter_sends_and_the_composer_says_so', () => {
  assert.equal(sendsOnKey({ key: 'Enter', metaKey: true, ctrlKey: false }), true);
  assert.equal(sendsOnKey({ key: 'Enter', metaKey: false, ctrlKey: true }), true);
  assert.equal(sendsOnKey({ key: 'Enter', metaKey: false, ctrlKey: false }), false);
  const html = chatPanel();
  assert.match(html, /aria-keyshortcuts="Control\+Enter Meta\+Enter"/);
  assert.ok(html.includes('Ctrl+Enter'), 'pista visible');
});
// The link is the page's first focusable element (Workspace renders it before the sidebar); verified with Tab in the browser.
test('R37_9_the_inbox_has_a_skip_link_to_its_conversation_list', () => {
  assert.match(
    renderToStaticMarkup(h(SkipLink, { view: 'inbox' })),
    /^<a[^>]*href="#conversaciones"[^>]*>Ir a conversaciones<\/a>$/,
  );
  assert.equal(renderToStaticMarkup(h(SkipLink, { view: 'dashboard' })), '');
  const html = wrap(h(InboxView, { me: me(), search: '', onSearch() {}, initialAssignment: null }));
  assert.match(html, /id="conversaciones"/);
});

const installation = {
  kapsoKey: false,
  webhookUrl: false,
  webhookSecret: false,
  agentModel: true,
  autoSend: true,
};
function firstSteps(platform: string | null) {
  return wrap(h(FirstSteps, { me: me('admin'), onNavigate() {} }), {
    '/hospital/connection': { configured: false, hospital: tenant },
    '/platform/installation': installation,
    '/channels': [],
    '/members/workload': { unassigned: 0, members: [] },
    'platform-subject': platform,
  });
}
test('R37_14_the_clinic_admin_reads_who_finishes_the_install_not_env_names', () => {
  const html = firstSteps(null);
  assert.ok(
    html.includes('Falta que el operador de la plataforma termine la instalación de WhatsApp'),
  );
  assert.ok(!html.includes('KAPSO_'), 'sin variables de entorno');
});
test('R37_14_the_platform_owner_still_sees_the_missing_keys', () => {
  assert.ok(firstSteps('sub-owner').includes('KAPSO_WEBHOOK_SECRET'));
});
