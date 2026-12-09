import { test } from 'node:test';
import assert from 'node:assert/strict';
import { appointmentBody, serviceSlots } from '../src/components/calendar-view.tsx';

// D5 · SRV-3, SRV-5, SRV-10 (docs/agendar-por-servicio.md): the desk offers only the hours the service fits and sends its versions.
const at = (hhmm: string) => `2026-12-14T${hhmm}:00Z`;
const slot = (
  hhmm: string,
  more: Partial<{
    offered: boolean;
    takenBy: number;
    reason: string;
    durationMinutes: number;
  }> = {},
) => ({
  startsAt: at(hhmm),
  durationMinutes: 30,
  offered: true,
  takenBy: 0,
  ...more,
});
test('SRV_3_a_60_minute_service_needs_the_next_slot_free_or_reserved_only_for_itself', () => {
  const starts = (slots: ReturnType<typeof slot>[]) =>
    serviceSlots(slots, 60).map((s) => s.startsAt);
  assert.deepEqual(starts([slot('15:00'), slot('15:30')]), [at('15:00')]);
  assert.deepEqual(
    starts([slot('15:00'), slot('15:30', { offered: false, reason: 'resource-reserved' })]),
    [at('15:00')],
  );
  assert.deepEqual(
    starts([slot('15:00', { offered: false, reason: 'resource-reserved' }), slot('15:30')]),
    [],
  );
  assert.deepEqual(
    starts([slot('15:00'), slot('15:30', { offered: false, reason: 'agenda-block' })]),
    [],
  );
  assert.deepEqual(
    starts([slot('15:00'), slot('15:30', { takenBy: 1, offered: false, reason: 'taken' })]),
    [],
  );
  assert.deepEqual(starts([slot('15:00')]), []);
  assert.deepEqual(serviceSlots([slot('15:00', { durationMinutes: 60 })], 60).length, 1);
});
test('SRV_5_the_body_carries_the_three_versions_and_without_a_service_is_as_before', () => {
  const base = { action: 'create', durationMinutes: 60 };
  const read = {
    professionals: [],
    bookingConfiguration: {
      configurationVersion: 0,
      suggestedDurationMinutes: null,
      resources: [],
    },
  };
  assert.deepEqual(appointmentBody(base, { id: 's-1', version: 3 }, read), {
    ...base,
    serviceId: 's-1',
    serviceVersion: 3,
    configurationVersion: 0,
  });
  assert.deepEqual(
    appointmentBody(
      base,
      { id: 's-1', version: 3 },
      { professionals: [], bookingConfiguration: null },
    ),
    { ...base, serviceId: 's-1', serviceVersion: 3 },
  );
  assert.deepEqual(appointmentBody(base, null, read), base);
});
