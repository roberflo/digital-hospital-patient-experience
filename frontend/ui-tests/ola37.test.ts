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

// RB-2e (docs/backend-ola37.md) amends R37-7: the card counts and opens who needs a reply, not who a person attends.
test('RB_2_waiting_for_the_team_opens_needs_reply', () => {
  const html = renderToStaticMarkup(
    h(DashboardView, { stats: { human: 2, needsReply: 5 }, onNavigate() {} }),
  );
  const card =
    /<a[^>]*href="([^"]*)"((?:(?!<\/a>).)*Esperando a su equipo(?:(?!<\/a>).)*)<\/a>/.exec(html);
  assert.equal(card?.[1].replaceAll('&amp;', '&'), '/?view=inbox&needsReply=true');
  assert.match(card?.[2] ?? '', />5</, 'la cifra es needsReply');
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

// ---- Revisión adversaria de 03fc9e4 (docs/ux-ola37.md §Revisión) ----
import { retryTarget, draftAfterRetry } from '../src/components/chat-panel.tsx';
import { nextRequest, AppointmentForm } from '../src/components/calendar-view.tsx';
import { ContactPicker } from '../src/components/form-dialog.tsx';

const own = (id: string, status: string, body = 'Le confirmo', at = '2026-10-25T10:00') =>
  message({ id, sender: 'human', status, body, createdAt: at + ':00Z', receivedAt: at + ':00Z' });
test('I_2_only_the_last_own_message_when_it_failed_can_be_retried', () => {
  const failedThenSent = [
    own('a', 'failed', 'Hola', '2026-10-25T10:01'),
    own('bb', 'sent', 'Otra', '2026-10-25T10:02'),
  ];
  assert.equal(retryTarget(failedThenSent as never, new Set()), null, 'una fallida vieja no');
  const twoFailed = [
    own('a', 'failed', 'Uno', '2026-10-25T10:01'),
    own('bb', 'failed', 'Dos', '2026-10-25T10:02'),
  ];
  assert.equal(retryTarget(twoFailed as never, new Set()), 'bb', 'sólo la última');
  const patientAfter = [
    own('a', 'failed'),
    message({ id: 'p', createdAt: '2026-10-25T11:00:00Z' }),
  ];
  assert.equal(retryTarget(patientAfter as never, new Set()), 'a', 'el paciente no cuenta');
  assert.equal(retryTarget(patientAfter as never, new Set(['a'])), null, 'usado una vez, no más');
  const media = [{ ...own('a', 'failed'), type: 'image', mediaId: 'm' }];
  assert.equal(retryTarget(media as never, new Set()), null, 'un archivo no se reenvía por texto');
});
test('I_2_two_failed_bubbles_offer_one_retry', () => {
  const html = chatPanel({
    messages: [
      own('a', 'failed', 'Uno', '2026-10-25T10:01'),
      own('bb', 'failed', 'Dos', '2026-10-25T10:02'),
    ],
  });
  assert.equal(html.match(/<button[^>]*>(?:(?!<\/button>).)*Reintentar/g)?.length, 1);
});
test('I_2_a_retry_that_went_out_empties_the_same_draft_and_only_that', () => {
  assert.equal(draftAfterRetry('Le confirmo ', 'Le confirmo', 'sent'), '');
  assert.equal(draftAfterRetry('Otra cosa', 'Le confirmo', 'sent'), 'Otra cosa');
  assert.equal(draftAfterRetry('Le confirmo', 'Le confirmo', 'failed'), 'Le confirmo');
});
test('M_2_the_same_appointment_keeps_its_key_and_another_gets_a_new_one', () => {
  const first = nextRequest(null, { a: 1 });
  assert.equal(nextRequest(first, { a: 1 }).key, first.key);
  assert.notEqual(nextRequest(first, { a: 2 }).key, first.key);
});
test('M_3_the_picker_selects_the_conversation_contact_not_the_first_of_the_patient', () => {
  const html = wrap(
    h(ContactPicker, { id: 'x', label: 'Paciente', patientId: 'p-1', contactId: 'k-1' } as never),
    {
      '/contacts?patientId=p-1': [
        { id: 'k-2', name: 'Otro' },
        { id: 'k-1', name: 'Paciente Sintético' },
      ],
    },
  );
  assert.match(html, /<option[^>]*value="k-1"[^>]*selected=""/);
});
test('M_4_R37_4_the_appointment_form_from_a_conversation_has_its_contact_chosen', () => {
  const html = wrap(
    h(AppointmentForm, {
      me: me(),
      day: '2026-10-25',
      patient: { contactId: 'k-1', patientId: 'p-1' },
      request: { save: async () => ({}), done() {} },
      onClose() {},
    } as never),
    {
      '/contacts?patientId=p-1': [
        { id: 'k-2', name: 'Otro' },
        { id: 'k-1', name: 'Paciente Sintético' },
      ],
    },
  );
  assert.match(html, /<option[^>]*value="k-1"[^>]*selected=""/);
  assert.ok(
    !html.includes('Buscar paciente vinculado'),
    'sin búsqueda: el paciente ya está elegido',
  );
});
function inbox({ error, search = '' }: { error?: Error; search?: string } = {}) {
  const g = globalThis as { location?: unknown };
  g.location = { search, href: 'http://x/' + search, pathname: '/' };
  try {
    // I-1: «Necesitan respuesta» reads every state, the same set /overview counts; otherwise the inbox opens on open ones.
    const key = search.includes('needsReply=true')
      ? '/conversations?assignment=all&page=1&needsReply=true'
      : '/conversations?assignment=all&page=1&state=open' +
        (search.includes('status=human') ? '&status=human' : '');
    const cache = new Map<string, unknown>(error ? [[key, { error }]] : []);
    return renderToStaticMarkup(
      h(
        SWRConfig,
        { value: { provider: () => cache as never } },
        h(InboxView, { me: me(), search: '', onSearch() {}, initialAssignment: null }),
      ),
    );
  } finally {
    delete g.location;
  }
}
test('M_4_R37_6_the_inbox_with_a_failed_read_shows_the_error_with_retry', () => {
  const html = inbox({ error: new Error('Error del servidor') });
  assert.ok(html.includes('No pudimos cargar las conversaciones'));
  assert.ok(button(html, 'Reintentar'));
  assert.ok(!html.includes('Cargando su espacio'));
});
test('M_4_R37_7_the_inbox_opened_with_status_human_starts_on_people', () => {
  const html = inbox({ search: '?view=inbox&status=human' });
  assert.match(html, /<button[^>]*aria-pressed="true"[^>]*>Personas</);
});
test('RB_2_the_inbox_opened_with_needs_reply_starts_filtered', () => {
  assert.match(
    inbox({ search: '?view=inbox&needsReply=true' }),
    /<button[^>]*aria-pressed="true"[^>]*>Necesitan respuesta</,
  );
  assert.match(inbox(), /<button[^>]*aria-pressed="false"[^>]*>Necesitan respuesta</);
});
test('RB_2_I1_needs_reply_reads_what_the_card_counts_every_state', () => {
  // The cached error answers only that exact read: seeing it proves the key carries no state=open.
  assert.ok(
    inbox({ error: new Error('x'), search: '?view=inbox&needsReply=true' }).includes(
      'No pudimos cargar las conversaciones',
    ),
  );
});
test('NIT_2_the_offline_live_region_is_always_there', () => {
  assert.match(
    inbox(),
    /role="status"[^>]*aria-live="polite"|aria-live="polite"[^>]*role="status"/,
  );
});
test('NIT_1_the_closed_window_actions_say_their_context', () => {
  const html = chatPanel({ sendBlock: windowBlock });
  assert.equal(
    html.match(/aria-label="Nota interna"/g)?.length,
    1,
    'un solo «Nota interna» a secas',
  );
  assert.match(html, /aria-label="Nota interna: ventana de WhatsApp cerrada"/);
  assert.match(html, /aria-label="Posponer 1 día: ventana de WhatsApp cerrada"/);
});
test('M_6_a_long_handoff_reason_unfolds_by_keyboard', () => {
  const chat = {
    unreadCount: 0,
    sendBlock: null,
    agentBlock: null,
    contact,
    channel: { id: 'ch-1', name: 'W' },
    handoff: { reason: 'Pregunta si puede tomar ibuprofeno', at: '2026-10-25T16:30:00Z' },
    conversation: { id: 'c-1', status: 'human', state: 'open', revision: 3 },
  };
  const html = wrap(h(ChatPanel, { chat, me: me(), onClose() {}, refresh() {} } as never), {
    '/conversations/c-1/messages': [],
  });
  assert.match(
    html,
    /<button[^>]*aria-expanded="false"[^>]*>(?:(?!<\/button>).)*Pregunta si puede tomar ibuprofeno/,
  );
});

// ---- Segunda revisión de 8e19c0e (docs/ux-ola37.md §Segunda revisión) ----
import {
  AgentTrail as AgentTrailForAnnounce,
  retryKey,
  settledBy,
  trailAnnouncement,
} from '../src/components/chat-panel.tsx';
test('M_a_a_retry_has_one_key_per_message_so_tabs_and_retries_in_flight_collapse', () => {
  assert.equal(retryKey('m-1'), 'retry:m-1');
  assert.equal(retryKey('m-1'), retryKey('m-1'));
  assert.notEqual(retryKey('m-1'), retryKey('m-2'));
});
test('M_e_a_text_that_went_out_settles_the_failed_bubbles_with_the_same_text', () => {
  const messages = [
    own('a', 'failed', 'Le confirmo', '2026-10-25T10:01'),
    own('b', 'failed', 'Otra', '2026-10-25T10:02'),
    message({ id: 'p', body: 'Le confirmo' }),
  ];
  assert.deepEqual(settledBy(messages as never, 'Le confirmo '), ['a']);
});
// Tercera revisión M-5: what the live region says, open and closed, and that the region is there before opening.
test('M_d_the_trail_says_it_opened_in_a_region_that_exists_before_it_opens', () => {
  assert.equal(trailAnnouncement(true), 'Rastro del agente abierto.');
  assert.equal(trailAnnouncement(false), '');
  const html = wrap(
    h(AgentTrailForAnnounce, { conversationId: 'c-1', zone: 'America/El_Salvador' }),
  );
  assert.match(html, /<span role="status" aria-live="polite" class="sr-only"><\/span>/);
});
