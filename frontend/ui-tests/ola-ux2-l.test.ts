import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createElement as h } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { readFileSync } from 'node:fs';
import { AgendaRowItem } from '../src/components/calendar-view.tsx';
import { AddWhatsappToRecord } from '../src/components/add-whatsapp-to-record.tsx';

// Oficio UX, ola 2, equipo L. Datos sintéticos.
const me = {
  subject: 'sub-1',
  name: 'Rosa Sintética',
  role: 'agent',
  tenant: { id: 't-1', name: 'Hospital Sintético', timeZone: 'America/El_Salvador', agentEnabled: true },
};
const agendaRow = (o: object = {}) =>
  renderToStaticMarkup(
    h(AgendaRowItem, {
      row: {
        appointmentId: 'a-1',
        patientId: 'p-1',
        displayName: 'Paciente Sintético',
        scheduledStart: '2026-12-10T15:00:00Z',
        durationMinutes: 30,
        status: 'booked',
        clinicianName: 'Dra. Sintética',
        placeName: 'Consultorio 1',
        overlaps: false,
        ...o,
      },
      me,
      day: '2026-12-10',
      hospital: 'https://hospital.example',
      confirmed: false,
      onModify() {},
      onCancel() {},
    } as unknown as Parameters<typeof AgendaRowItem>[0]),
  );


test('D2-6_the_whatsapp_goes_to_the_edit_screen_in_a_post_body_and_never_in_a_url', () => {
  const html = renderToStaticMarkup(
    h(AddWhatsappToRecord, { hospital: 'https://hospital.example', patientId: 'p-1', phone: '70000001' }),
  );
  // A form POST (new tab) to Hospital's handoff door: the phone is a hidden BODY field.
  assert.match(html, /<form[^>]*method="post"/);
  assert.match(html, /action="https:\/\/hospital\.example\/api\/patients\/contact-handoff"/);
  assert.match(html, /target="_blank"/);
  assert.match(html, /<input type="hidden" name="phone" value="\+50370000001"\/>/);
  assert.match(html, /<input type="hidden" name="patientId" value="p-1"\/>/);
  // …and in no attribute that is a URL: not the action, not an href.
  const action = /action="([^"]*)"/.exec(html)![1];
  assert.doesNotMatch(action, /7000|\+503/);
  assert.doesNotMatch(html, /href="[^"]*(7000|\+503)/);
  assert.match(html, /Añadir este WhatsApp al expediente/);
  // It says what happens: the person saves in Hospital — Recepción writes nothing.
  assert.match(html, /usted lo revisa y guarda allí/);
});

// ── G-4 (decidida por el consejo … por delegación del dueño 2026-12-08): una sola agenda dueña, la de Hospital ──

test('G4_the_desk_calendar_only_sends_create_reschedule_and_cancel', () => {
  // La guarda lee el CAMINO DE ENVÍO real (no una lista): cada `action:` que arma calendar-view.tsx.
  const source = readFileSync(new URL('../src/components/calendar-view.tsx', import.meta.url), 'utf8').replace(
    /\/\*[\s\S]*?\*\//g,
    '',
  );
  const sent = new Set([...source.matchAll(/action:\s*(?:modify\s*\?\s*)?'([a-z-]+)'(?:\s*:\s*'([a-z-]+)')?/g)].flatMap((m) => [m[1], m[2]]).filter(Boolean));
  assert.deepEqual([...sent].sort(), ['cancel', 'create', 'reschedule']);
  // Si alguien añade «arrive», «no-show» o «charge» al calendario de Recepción, esta prueba falla: esos actos son de Hospital.
});

test('G4_a_row_has_no_attendance_or_charge_control_and_links_to_hospital_in_one_click', () => {
  for (const status of ['booked', 'arrived', 'in-progress', 'fulfilled', 'not-recorded']) {
    const html = agendaRow({ status });
    for (const verb of ['Llegó', 'No vino', 'Cobrar', 'Abrir consulta', 'Resolver']) {
      assert.doesNotMatch(html, new RegExp(`<button[^>]*>[^<]*${verb}`), `${status}: «${verb}» belongs to Hospital`);
    }
    // El 100 % de las filas lleva el enlace K-4 a la cita en Hospital.
    assert.match(html, /returnTo=%2Fes%2Fagenda%3Fday%3D2026-12-10%26appointment%3Da-1/, `${status}: no K-4 link`);
  }
});
