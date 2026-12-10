import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createElement as h } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { AddWhatsappToRecord } from '../src/components/add-whatsapp-to-record.tsx';

// Oficio UX, ola 2, equipo L. Datos sintéticos.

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
