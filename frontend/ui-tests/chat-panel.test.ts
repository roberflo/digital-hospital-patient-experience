import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createElement as h } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { SWRConfig } from 'swr';
import {
  AgentTrail,
  ChatPanel,
  TrailSteps,
  jumpBehavior,
  messageAnchor,
  nextAppointment,
  appointmentLabel,
  TemplatePreview,
  templatePreview,
  trailKey,
} from '../src/components/chat-panel.tsx';

// RXE-C1/C2/C4 on the real inbox bubble: the action is where the person reads the message, and only there.
const LABEL = 'Guardar en el expediente';
type Over = { sender?: string; type?: string; patientId?: string; role?: string; saved?: string };
function render({
  sender = 'patient',
  type = 'image',
  patientId = 'p-1',
  role = 'doctor',
  saved,
}: Over = {}) {
  const conversation = { id: 'c-1', status: 'human', assignedTo: 'doc-1' };
  const contact = { id: 'k-1', name: 'Paciente Sintético', phone: '50370000000', patientId };
  const chat = {
    unreadCount: 0,
    sendBlock: null,
    agentBlock: null,
    handoff: null,
    conversation,
    contact,
    channel: { id: 'ch-1', name: 'WhatsApp' },
  };
  const me = {
    subject: 'doc-1',
    name: 'Dra. Sintética',
    role,
    tenant: {
      id: 't-1',
      name: 'Hospital Sintético',
      timeZone: 'America/El_Salvador',
      agentEnabled: true,
    },
  };
  const message = {
    id: 'm-1',
    sender,
    body: '[imagen]',
    type,
    mediaId: type === 'text' ? undefined : 'media-1',
    hospitalAttachmentId: saved,
    status: 'received',
    createdAt: '2026-10-25T10:00:00Z',
    receivedAt: '2026-10-25T10:00:00Z',
  };
  const swr = { fallback: { '/conversations/c-1/messages': [message] }, provider: () => new Map() };
  // Synthetic fixtures with only the fields the bubble reads.
  return renderToStaticMarkup(
    h(
      SWRConfig,
      { value: swr },
      h(ChatPanel, { chat, me, onClose() {}, refresh() {} } as unknown as Parameters<
        typeof ChatPanel
      >[0]),
    ),
  );
}
test('RXE_C1_the_inbox_offers_it_on_an_inbound_image_of_a_linked_contact_to_a_doctor', () => {
  assert.ok(render().includes(LABEL));
});
test('RXE_C1_the_inbox_does_not_offer_it_otherwise', () => {
  for (const over of [
    { sender: 'human' },
    { sender: 'agent' },
    { type: 'text' },
    { type: 'audio' },
    { patientId: '' },
    { role: 'agent' },
    { role: 'admin' },
  ] as Over[])
    assert.ok(!render(over).includes(LABEL), JSON.stringify(over));
});
test('RXE_C4_a_saved_message_shows_it_is_in_the_record_instead_of_the_action', () => {
  const html = render({ saved: 'a-1' });
  assert.ok(html.includes('Guardado en el expediente'));
  assert.ok(!html.includes(LABEL));
});

// docs/agent-trail.md S1: the agent notice (criteria 3, 5) and the trail inside it (3, 4, 6).
const zone = {
  id: 't-1',
  name: 'Hospital Sintético',
  timeZone: 'America/El_Salvador',
  agentEnabled: true,
};
function notice(chat: object, tenant: object = {}) {
  const base = {
    unreadCount: 0,
    sendBlock: null,
    agentBlock: null,
    handoff: null,
    contact: { id: 'k-1', name: 'Paciente Sintético', phone: '50370000000' },
    channel: { id: 'ch-1', name: 'WhatsApp' },
  };
  const me = { subject: 'doc-1', name: 'Ana', role: 'agent', tenant: { ...zone, ...tenant } };
  const swr = { fallback: { '/conversations/c-1/messages': [] }, provider: () => new Map() };
  return renderToStaticMarkup(
    h(
      SWRConfig,
      { value: swr },
      h(ChatPanel, {
        chat: { ...base, ...chat },
        me,
        onClose() {},
        refresh() {},
      } as unknown as Parameters<typeof ChatPanel>[0]),
    ),
  );
}
const tomar = (html: string) => /<button[^>]*>Tomar conversación/.exec(html)?.[0] ?? '';
test('AT_5_an_agent_conversation_whose_number_is_off_does_not_claim_the_agent_attends_and_can_be_taken', () => {
  const html = notice({
    conversation: { id: 'c-1', status: 'agent' },
    agentBlock: { code: 'channel', reason: 'El número está desactivado.' },
  });
  assert.ok(!html.includes('El agente está atendiendo'));
  const badge = html.slice(html.indexOf('whitespace-nowrap'), html.indexOf('Tomar conversación'));
  assert.ok(
    badge.includes('Sin atender') && !badge.includes('Agente IA'),
    'insignia de la cabecera',
  );
  assert.ok(html.includes('El agente no podría responder: El número está desactivado.'));
  assert.ok(tomar(html) && !/\sdisabled=/.test(tomar(html)), tomar(html));
});
test('AT_3_the_handoff_notice_says_the_reason_and_the_hour_in_the_tenants_zone', () => {
  const html = notice({
    conversation: { id: 'c-1', status: 'human' },
    handoff: { reason: 'Pidió hablar con una persona', at: '2026-10-25T16:30:00Z' },
  });
  assert.ok(html.includes('Pidió hablar con una persona'));
  assert.ok(html.includes('10:30'), 'hora de El Salvador (UTC-6)');
});
function trail(items: object[], extra: Record<string, unknown> = {}) {
  const fallback = {
    '/activity-feed?conversationId=c-1&page=1': {
      items,
      total: items.length,
      page: 1,
      pageSize: 30,
      careCounts: {},
    },
  };
  return renderToStaticMarkup(
    h(
      SWRConfig,
      { value: { fallback, provider: () => new Map() } },
      // Ola 37: the steps live in the trail's sheet; TrailSteps is what the open sheet shows.
      h(TrailSteps, { conversationId: 'c-1', zone: zone.timeZone, ...extra }),
    ),
  );
}
const step = (o: object) => ({
  id: 's-1',
  kind: 'note',
  category: 'note',
  actor: 'Sistema',
  actorRole: 'system',
  careType: 'system',
  body: '',
  createdAt: '2026-10-25T16:30:00Z',
  ...o,
});
test('AT_3_a_handoff_step_shows_who_when_and_the_reason', () => {
  const html = trail([
    step({ kind: 'handoff', actor: 'Agente', body: 'Pidió hablar con una persona' }),
  ]);
  for (const text of ['Agente', '10:30', '25 de octubre de 2026', 'Pidió hablar con una persona'])
    assert.ok(html.includes(text), text);
});
test('AT_4_a_withheld_answer_reads_as_such_with_its_category_and_says_the_text_was_not_kept', () => {
  const html = trail([
    step({ kind: 'guard', category: 'review', body: 'Respuesta automática retenida: dosis.' }),
  ]);
  for (const text of ['Retuvo una respuesta automática', 'dosis', 'El texto retenido no se guardó'])
    assert.ok(html.includes(text), text);
});
test('AT_6_an_empty_trail_says_so_in_one_sentence', () => {
  assert.ok(trail([]).includes('El agente no hizo nada en esta conversación.'));
});
test('AT_closed_by_default_it_shows_no_steps_and_asks_for_nothing', () => {
  const html = renderToStaticMarkup(
    h(
      SWRConfig,
      { value: { provider: () => new Map() } },
      h(AgentTrail, { conversationId: 'c-1', zone: zone.timeZone }),
    ),
  );
  assert.ok(html.includes('aria-expanded="false"'));
  assert.ok(!html.includes('El agente no hizo nada'));
});

test('AT_closed_the_trail_asks_for_nothing_the_key_is_null_and_open_it_names_the_conversation', () => {
  assert.equal(trailKey(false, 'c-1', 1), null);
  assert.equal(trailKey(true, 'c-1', 2), '/activity-feed?conversationId=c-1&page=2');
  assert.ok(!String(trailKey(true, 'c-1', 1)).includes('contactId'));
});

test('AT_10_the_trail_loading_spinner_does_not_animate_with_reduced_motion', () => {
  // No fallback: the open trail has no data yet and shows the spinner.
  const html = renderToStaticMarkup(
    h(
      SWRConfig,
      { value: { provider: () => new Map(), fetcher: () => new Promise(() => {}) } },
      h(TrailSteps, { conversationId: 'c-1', zone: 'America/El_Salvador' }),
    ),
  );
  assert.match(html, /aria-label="Cargando"/);
  assert.match(html, /motion-reduce:animate-none/);
});

// RB-3 (docs/backend-ola37.md): a step that belongs to a message leads to it; one without, offers nothing.
test('RB_3_a_step_with_a_message_offers_ver_mensaje', () => {
  const html = trail(
    [
      step({ id: 's-1', kind: 'response', body: 'Respuesta al paciente', messageId: 'm-7' }),
      step({ id: 's-2', kind: 'note', body: 'Nota sin mensaje' }),
    ],
    { onMessage() {} },
  );
  assert.equal(html.match(/>Ver mensaje</g)?.length, 1);
  assert.ok(!html.includes('m-7'), 'el id no se pinta');
});
test('RB_3_each_bubble_is_an_anchor', () => {
  const html = render({ type: 'text' });
  assert.equal(messageAnchor('m-1'), 'mensaje-m-1');
  assert.match(html, /id="mensaje-m-1"[^>]*tabindex="-1"|tabindex="-1"[^>]*id="mensaje-m-1"/);
});
test('RB_3_M7_the_focused_bubble_shows_its_focus', () => {
  const bubble = /<div[^>]*id="mensaje-m-1"[^>]*>/.exec(render({ type: 'text' }))?.[0] ?? '';
  assert.match(bubble, /focus-visible:ring-2/);
});
test('RB_3_reduced_motion_jumps_without_animation', () => {
  assert.equal(jumpBehavior(true), 'auto');
  assert.equal(jumpBehavior(false), 'smooth');
});

// D5 · RCT-6, RCT-14, RCT-15 (docs/recontacto-con-plantilla.md): templates inline in the closed-window notice.
const catalogue = {
  enabled: true,
  consent: true,
  templates: [
    {
      name: 'recepcion_seguimiento_v1',
      purpose: 'Seguimiento',
      status: 'APPROVED',
      ready: true,
      needsAppointment: false,
      preview: 'Hola, te escribimos de *Hospital Sintético*.',
    },
    {
      name: 'recepcion_presupuesto_listo_v1',
      purpose: 'Presupuesto listo',
      status: 'PENDING',
      ready: false,
      needsAppointment: false,
      preview: 'Hola, tu presupuesto…',
    },
    {
      name: 'recepcion_cita_novedad_v1',
      purpose: 'Novedad de cita',
      status: 'NOT_FOUND',
      ready: false,
      needsAppointment: true,
      preview: 'Hola, tu cita del {{fecha}} a las {{hora}}.',
    },
  ],
  appointments: [
    { appointmentId: 'a-2', startsAt: '2026-12-20T15:00:00Z', fecha: '20/12/2026', hora: '09:00' },
    { appointmentId: 'a-1', startsAt: '2026-12-12T16:00:00Z', fecha: '12/12/2026', hora: '10:00' },
  ],
};
function windowClosed(outreach: object, messages: object[] = []) {
  const chat = {
    unreadCount: 0,
    sendBlock: { code: 'window', reason: 'Ventana de 24 horas cerrada.' },
    agentBlock: null,
    handoff: null,
    conversation: { id: 'c-1', status: 'human', assignedTo: 'rec-1' },
    contact: { id: 'k-1', name: 'Paciente Sintético', phone: '50370000000', patientId: 'p-1' },
    channel: { id: 'ch-1', name: 'WhatsApp' },
  };
  const me = { subject: 'rec-1', name: 'Recepción', role: 'agent', tenant: zone };
  const swr = {
    fallback: { '/conversations/c-1/messages': messages, '/conversations/c-1/templates': outreach },
    provider: () => new Map(),
  };
  return renderToStaticMarkup(
    h(
      SWRConfig,
      { value: swr },
      h(ChatPanel, { chat, me, onClose() {}, refresh() {} } as unknown as Parameters<
        typeof ChatPanel
      >[0]),
    ),
  );
}
const templateButton = (html: string, purpose: string) =>
  new RegExp(`<button[^>]*>(?:(?!</button>).)*${purpose}(?:(?!</button>).)*</button>`).exec(
    html,
  )?.[0] ?? '';
test('RCT_14_the_closed_window_offers_the_catalogue_with_its_meta_state_and_only_approved_ones_act', () => {
  const html = windowClosed(catalogue);
  const ready = templateButton(html, 'Seguimiento');
  assert.ok(ready.includes('Aprobada') && ready.includes('aria-disabled="false"'), ready);
  const pending = templateButton(html, 'Presupuesto listo');
  assert.ok(
    pending.includes('Pendiente en Meta') && pending.includes('aria-disabled="true"'),
    pending,
  );
  const missing = templateButton(html, 'Novedad de cita');
  assert.ok(
    missing.includes('No existe en Meta') && missing.includes('aria-disabled="true"'),
    missing,
  );
  // R37-3 stays: the other ways out are still there, and nothing says the window reopened.
  assert.ok(html.includes('Llamar') && html.includes('Nota interna'));
  assert.ok(!/se reabri|ventana abierta/i.test(html));
});
test('RCT_14_novedad_starts_on_the_next_appointment_and_the_preview_is_literal', () => {
  const next = nextAppointment(catalogue.appointments);
  assert.equal(next.appointmentId, 'a-1');
  assert.equal(
    templatePreview(catalogue.templates[2], next),
    'Hola, tu cita del 12/12/2026 a las 10:00.',
  );
});
test('RCT_6_without_consent_no_template_is_offered_and_it_says_why', () => {
  const html = windowClosed({ ...catalogue, consent: false });
  assert.ok(html.includes('no ha autorizado mensajes por WhatsApp'));
  assert.ok(!templateButton(html, 'Seguimiento'));
});
test('RCT_13_with_the_gate_off_nothing_is_offered', () => {
  const html = windowClosed({ enabled: false, consent: true, templates: [], appointments: [] });
  assert.ok(!html.includes('plantilla aprobada') && !templateButton(html, 'Seguimiento'));
  assert.ok(html.includes('Llamar'));
});
test('RCT_15_a_template_in_the_thread_says_so_with_its_delivery_and_never_its_request', () => {
  const html = windowClosed({ enabled: false, consent: true, templates: [], appointments: [] }, [
    {
      id: 'm-t',
      sender: 'human',
      body: 'Hola, te escribimos de *Hospital Sintético*.',
      type: 'template',
      mediaName: 'recepcion_seguimiento_v1@-',
      status: 'delivered',
      createdAt: '2026-12-08T10:00:00Z',
      receivedAt: '2026-12-08T10:00:00Z',
    },
  ]);
  assert.ok(html.includes('Plantilla'));
  assert.ok(html.includes('title="Entregado"'));
  assert.ok(!html.includes('recepcion_seguimiento_v1@'));
});
test('AVC_15_an_automatic_notice_reads_as_the_clinics_not_the_patients', () => {
  const html = windowClosed({ enabled: false, consent: true, templates: [], appointments: [] }, [
    {
      id: 'm-n',
      sender: 'system',
      body: 'Hola, tu cita en *Hospital Sintético* del 12/12/2026 a las 10:00 fue cancelada por la clínica.',
      type: 'template',
      status: 'sent',
      createdAt: '2026-12-08T10:00:00Z',
      receivedAt: '2026-12-08T10:00:00Z',
    },
  ]);
  assert.ok(html.includes('Avisos automáticos') && html.includes('Plantilla'));
});

// Review of round 1 (UX): what the desk needs to tell appointments, states and failures apart.
test('RCT_14_novedad_prefers_the_next_booked_appointment_over_a_cancelled_one', () => {
  const next = nextAppointment([
    {
      appointmentId: 'c-1',
      startsAt: '2026-12-12T16:00:00Z',
      fecha: '12/12/2026',
      hora: '10:00',
      status: 'cancelled-by-clinic',
    },
    {
      appointmentId: 'b-1',
      startsAt: '2026-12-15T16:00:00Z',
      fecha: '15/12/2026',
      hora: '10:00',
      status: 'booked',
    },
  ]);
  assert.equal(next.appointmentId, 'b-1');
});
test('RCT_14_each_appointment_option_says_its_service_and_state', () => {
  assert.equal(
    appointmentLabel({
      appointmentId: 'c-1',
      startsAt: '',
      fecha: '12/12/2026',
      hora: '10:30',
      status: 'cancelled-by-clinic',
      service: 'Limpieza',
    }),
    '12/12/2026 · 10:30 · Limpieza · Cancelada por el hospital',
  );
  assert.equal(
    appointmentLabel({
      appointmentId: 'b-1',
      startsAt: '',
      fecha: '15/12/2026',
      hora: '09:00',
      status: 'booked',
      service: null,
    }),
    '15/12/2026 · 09:00',
  );
});
test('RCT_14_the_preview_is_what_whatsapp_shows_bold_and_footer', () => {
  const html = renderToStaticMarkup(
    h(TemplatePreview, {
      template: {
        ...catalogue.templates[0],
        footer: 'Si no deseas recibir estos mensajes, responde BAJA.',
      },
    }),
  );
  assert.ok(html.includes('<strong>Hospital Sintético</strong>'), html);
  assert.ok(!html.includes('*Hospital'), html);
  assert.ok(html.includes('Si no deseas recibir estos mensajes, responde BAJA.'), html);
});
test('RCT_14_meta_failing_is_said_not_hidden', () => {
  const html = windowClosed({
    ...catalogue,
    templates: [],
    templatesError:
      'No se pudieron consultar las plantillas en Meta. Inténtalo de nuevo en unos minutos.',
  });
  assert.ok(html.includes('No se pudieron consultar las plantillas en Meta.'), html);
});
test('RCT_14_why_novedad_is_off_is_visible_text_tied_to_the_button', () => {
  const html = windowClosed({
    ...catalogue,
    templates: catalogue.templates.map((t) => ({ ...t, status: 'APPROVED', ready: true })),
    appointments: [],
    appointmentsError: 'El contacto no está vinculado a un paciente de Hospital.',
  });
  const novedad = templateButton(html, 'Novedad de cita');
  assert.ok(
    novedad.includes('aria-disabled="true"') && novedad.includes('aria-describedby="'),
    novedad,
  );
  const id = /aria-describedby="([^"]+)"/.exec(novedad)?.[1];
  assert.match(
    html,
    new RegExp(`id="${id}"[^>]*>El contacto no está vinculado a un paciente de Hospital.<`),
  );
});
test('RCT_14_approved_with_another_shape_says_so', () => {
  const html = windowClosed({
    ...catalogue,
    templates: [{ ...catalogue.templates[0], ready: false }],
  });
  assert.ok(
    templateButton(html, 'Seguimiento').includes('Aprobada con otra forma: revísala en Meta'),
  );
});
test('RCT_11_after_a_template_today_it_says_it_waits_instead_of_offering_more', () => {
  const html = windowClosed({ ...catalogue, waiting: true });
  assert.ok(html.includes('Enviada hoy · esperando respuesta'), html);
  assert.ok(!templateButton(html, 'Seguimiento'));
});
