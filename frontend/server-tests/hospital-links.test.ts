import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  hospitalAgenda,
  hospitalAppointment,
  hospitalOrigin,
  hospitalPatient,
  hospitalRegister,
} from '../src/lib/hospital-links.ts';

const entry = 'https://hospital.example/api/auth/idp?returnTo=%2Fes';
// Every link enters through Hospital's identity provider (HospitalClient.EntryUrl): a browser still signed in
// to Hospital as ANOTHER hospital must never open that hospital's page from this workspace.
const returnTo = (href: string) => {
  const url = new URL(href);
  assert.equal(url.origin, 'https://hospital.example');
  assert.equal(url.pathname, '/api/auth/idp');
  return url.searchParams.get('returnTo');
};

test('E8_links_go_where_the_work_is_through_the_identity_provider', () => {
  const origin = hospitalOrigin(entry)!;
  assert.equal(origin, 'https://hospital.example');
  assert.equal(returnTo(hospitalPatient(origin, 'p-1')), '/es/patients/p-1');
  assert.equal(
    returnTo(hospitalAppointment(origin, '2026-12-10', 'a-1')),
    '/es/agenda?day=2026-12-10&appointment=a-1',
  );
  assert.equal(returnTo(hospitalAgenda(origin)), '/es/agenda');
});

test('E9_registration_opens_through_the_identity_provider_without_the_contacts_phi', () => {
  // K-1 revised (2026-12-09): name and phone never travel in a URL (history, access logs, RSC requests).
  const href = hospitalRegister('https://hospital.example');
  assert.equal(returnTo(href), '/es/patients/new');
  assert.doesNotMatch(decodeURIComponent(href), /Ana|503|phone|name=/);
});

test('an_unusable_hospital_url_links_nowhere', () => {
  assert.equal(hospitalOrigin(undefined), null);
  assert.equal(hospitalOrigin('not a url'), null);
  assert.equal(hospitalOrigin('javascript:alert(1)'), null);
});
