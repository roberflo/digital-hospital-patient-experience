// Plan «oficio UX», equipo E (Recepción): E-7…E-11, leído del marcado real de cada componente.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createElement as h } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import {
  AgendaRowItem,
  agendaStatusLabels,
  confirmedByWhatsApp,
} from '../src/components/calendar-view.tsx';
import { NoPatientFound } from '../src/components/hospital-connection.tsx';
import Login from '../src/components/login.tsx';

const me = {
  subject: 'sub-1',
  name: 'Rosa Sintética',
  role: 'agent',
  tenant: {
    id: 't-1',
    name: 'Hospital Sintético',
    timeZone: 'America/El_Salvador',
    agentEnabled: true,
  },
};
const row = (o: object = {}) => ({
  appointmentId: 'a-1',
  patientId: 'p-1',
  displayName: 'Paciente Sintético',
  scheduledStart: '2026-12-10T15:00:00Z',
  durationMinutes: 30,
  status: 'in-progress',
  clinicianName: 'Dra. Sintética',
  placeName: 'Consultorio 1',
  overlaps: false,
  ...o,
});
const agendaRow = (o: object = {}, extra: object = {}) =>
  renderToStaticMarkup(
    h(AgendaRowItem, {
      row: row(o),
      me,
      day: '2026-12-10',
      hospital: 'https://hospital.example',
      confirmed: false,
      onModify() {},
      onCancel() {},
      ...extra,
    } as unknown as Parameters<typeof AgendaRowItem>[0]),
  );

test('E7_in_progress_reads_en_consulta_never_the_raw_code', () => {
  const html = agendaRow();
  assert.match(html, /En consulta/);
  assert.doesNotMatch(html, />in-progress</);
  assert.equal(agendaStatusLabels['in-progress'], 'En consulta');
});

test('E8_the_row_opens_the_patient_and_the_appointment_in_hospital_through_its_sign_in', () => {
  const html = agendaRow();
  const hrefs = [...html.matchAll(/href="([^"]+)"/g)].map((m) => new URL(m[1].replaceAll('&amp;', '&')));
  // Through Hospital's identity provider, never straight to the page (a session of another hospital would open it).
  assert.deepEqual(
    hrefs.map((u) => [u.pathname, u.searchParams.get('returnTo')]),
    [
      ['/api/auth/idp', '/es/patients/p-1'],
      ['/api/auth/idp', '/es/agenda?day=2026-12-10&appointment=a-1'],
    ],
  );
  assert.match(html, /aria-label="Ver la cita de Paciente Sintético en Hospital"/);
  // Without a Hospital address the row links nowhere rather than to a guess.
  const offline = agendaRow({}, { hospital: null });
  assert.doesNotMatch(offline, /hospital\.example/);
  assert.match(offline, /Paciente Sintético/);
});

test('E10_the_row_says_who_confirmed_by_whatsapp', () => {
  assert.match(agendaRow({ status: 'booked' }, { confirmed: true }), /Confirmó por WhatsApp/);
  assert.doesNotMatch(agendaRow({ status: 'booked' }), /Confirmó por WhatsApp/);
});

test('E10_a_confirmation_counts_only_for_the_same_appointment_at_the_same_instant_still_booked', () => {
  const confirmed = [
    { appointmentId: 'a-1', startsAt: '2026-12-10T15:00:00+00:00', status: 'confirmed' },
  ];
  // Same appointment, same instant (another spelling of it), still booked → confirmed.
  assert.equal(confirmedByWhatsApp(row({ status: 'booked' }), confirmed), true);
  // Rescheduled after the patient confirmed: same id, another hour — the desk must confirm the new time.
  assert.equal(
    confirmedByWhatsApp(row({ status: 'booked', scheduledStart: '2026-12-10T22:00:00Z' }), confirmed),
    false,
  );
  // Cancelled after confirming: never «Confirmó» next to «Cancelada por paciente».
  assert.equal(confirmedByWhatsApp(row({ status: 'cancelled-by-patient' }), confirmed), false);
  // A reminder that was not confirmed, or another appointment, does not count.
  assert.equal(
    confirmedByWhatsApp(row({ status: 'booked' }), [{ ...confirmed[0], status: 'sent' }]),
    false,
  );
  assert.equal(confirmedByWhatsApp(row({ status: 'booked', appointmentId: 'a-2' }), confirmed), false);
  assert.equal(confirmedByWhatsApp(row({ status: 'booked' }), undefined), false);
});

test('E10_tomorrows_reminders_live_in_the_agenda_not_in_the_agent_view', () => {
  const agent = readFileSync(new URL('../src/components/agent-view.tsx', import.meta.url), 'utf8');
  const calendar = readFileSync(
    new URL('../src/components/calendar-view.tsx', import.meta.url),
    'utf8',
  );
  assert.doesNotMatch(agent, /<TomorrowReminders/);
  assert.match(calendar, /<TomorrowReminders me=\{me\} \/>/);
});

test('E9_no_match_offers_registering_in_hospital_without_phi_in_the_url', () => {
  const contact = { id: 'k-1', name: 'Ana Sintética', phone: '50370000000', patientId: null };
  const html = renderToStaticMarkup(
    h(NoPatientFound, { contact, hospital: 'https://hospital.example' } as unknown as Parameters<
      typeof NoPatientFound
    >[0]),
  );
  assert.match(html, /Registrar en Hospital/);
  const href = /href="([^"]+)"/.exec(html)![1].replaceAll('&amp;', '&');
  const url = new URL(href);
  assert.equal(url.pathname, '/api/auth/idp');
  assert.equal(url.searchParams.get('returnTo'), '/es/patients/new');
  // K-1 revised: the contact's name and phone never travel in the address.
  assert.doesNotMatch(decodeURIComponent(href), /Ana|70000000/);
  // Without Hospital's address, the sentence stays and no dead link is drawn.
  const none = renderToStaticMarkup(
    h(NoPatientFound, { contact, hospital: null } as unknown as Parameters<
      typeof NoPatientFound
    >[0]),
  );
  assert.doesNotMatch(none, /<a /);
});

test('E11_login_does_not_promise_hospitals_session_and_says_why_the_password', () => {
  const html = renderToStaticMarkup(h(Login, {}));
  assert.doesNotMatch(html, /podrás continuar con ella/);
  assert.match(html, /mismo usuario y contraseña de Hospital/);
  assert.match(html, /te pide la contraseña aunque Hospital esté abierto/);
});
