import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  hospitalAppointment,
  hospitalOrigin,
  hospitalPatient,
  hospitalRegister,
} from '../src/lib/hospital-links.ts';

const entry = 'https://hospital.example/api/auth/idp?returnTo=%2Fes';

test('E8_links_go_where_the_work_is_never_the_home_page', () => {
  const origin = hospitalOrigin(entry)!;
  assert.equal(origin, 'https://hospital.example');
  assert.equal(hospitalPatient(origin, 'p-1'), 'https://hospital.example/es/patients/p-1');
  assert.equal(
    hospitalAppointment(origin, '2026-12-10', 'a-1'),
    'https://hospital.example/es/agenda?day=2026-12-10&appointment=a-1',
  );
});

test('E9_registration_is_prefilled_with_the_contacts_name_and_whatsapp_number', () => {
  const url = new URL(hospitalRegister('https://hospital.example', 'Ana Sintética', '50370000000'));
  assert.equal(url.pathname, '/es/patients/new');
  assert.equal(url.searchParams.get('shape'), 'name-tokens');
  assert.equal(url.searchParams.get('q'), 'Ana Sintética');
  assert.equal(url.searchParams.get('name'), 'Ana Sintética');
  assert.equal(url.searchParams.get('phone'), '+50370000000');
});

test('an_unusable_hospital_url_links_nowhere', () => {
  assert.equal(hospitalOrigin(undefined), null);
  assert.equal(hospitalOrigin('not a url'), null);
  assert.equal(hospitalOrigin('javascript:alert(1)'), null);
});
