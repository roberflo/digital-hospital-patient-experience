import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createElement as h } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { ChangeNotices } from '../src/components/appointment-reminders.tsx';

// D5 · AVC-15 (docs/aviso-de-cambio-de-cita.md): the desk sees each clinic-change notice with its state and its reason.
test('AVC_15_the_queue_shows_each_notice_with_its_state_and_reason', () => {
  const html = renderToStaticMarkup(
    h(ChangeNotices, {
      format: (v: string) => v.slice(0, 10),
      notices: [
        {
          id: 'n-1',
          patientName: 'Paciente Sintético',
          kind: 'cancelled',
          startsAt: '2026-12-14T15:00:00Z',
          status: 'sent',
          deliveryStatus: 'read',
        },
        {
          id: 'n-2',
          patientName: 'Otra Paciente',
          kind: 'moved',
          startsAt: '2026-12-15T16:00:00Z',
          status: 'pending',
          reason: 'Plantilla pendiente de aprobación.',
        },
        {
          id: 'n-4',
          patientName: 'Tercera Paciente',
          kind: 'moved',
          startsAt: '2026-12-16T16:00:00Z',
          status: 'pending',
        },
        {
          id: 'n-3',
          kind: 'cancelled',
          startsAt: '2026-12-09T15:00:00Z',
          status: 'skipped',
          reason: 'La cita ya pasó o empieza en menos de 15 minutos.',
        },
      ],
    }),
  );
  assert.ok(html.includes('La clínica canceló la cita del 2026-12-14') && html.includes('Leído'));
  assert.ok(html.includes('La clínica movió la cita al 2026-12-15'));
  // Waiting on Meta is not «going fine»: the patient does not know yet (review of round 1).
  assert.match(html, /data-variant="destructive"[^>]*>Bloqueado: plantilla pendiente</);
  assert.ok(html.includes('La clínica movió la cita al 2026-12-16') && html.includes('Programado'));
  assert.ok(html.includes('Plantilla pendiente de aprobación.'));
  assert.ok(html.includes('Omitido') && html.includes('menos de 15 minutos'));
});
