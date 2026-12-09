// docs/agent-menores.md MEN-6: la ficha del contacto lista sus dependientes como Hospital los responde ahora.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createElement as h } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { SWRConfig } from 'swr';
import { Dependents, age } from '../src/components/hospital-connection.tsx';

const contact = { id: 'k-1', name: 'Marta Sintética', phone: '50370000000', patientId: 'p-1' };
const render = (rows: object[]) =>
  renderToStaticMarkup(
    h(
      SWRConfig,
      { value: { provider: () => new Map(), fallback: { '/contacts/k-1/dependents': rows } } },
      h(Dependents, { contact: contact as never }),
    ),
  );

test('cada dependiente con su nombre de pila, edad e insignia', () => {
  const html = render([
    {
      patientId: 'c-1',
      firstName: 'Luis',
      birthDate: '2015-05-03',
      guardianRightsApply: true,
      source: 'whatsapp',
    },
    {
      patientId: 'c-2',
      firstName: 'Ana',
      birthDate: '2007-01-01',
      guardianRightsApply: false,
      source: 'staff',
    },
  ]);
  assert.match(html, /Luis · \d+ años/);
  assert.match(html, /Menor · tutor/);
  assert.match(html, /Cumplió 18: ya no se agenda desde este teléfono/);
  assert.equal(html.match(/Desvincular/g)?.length, 2);
  assert.doesNotMatch(html, /Sintético|Prueba/); // sin apellidos: sólo el nombre de pila
});

test('sin dependientes no se muestra la sección', () => {
  assert.equal(render([]), '');
});

test('la edad cuenta el cumpleaños', () => {
  assert.equal(age('2008-12-09', new Date(2026, 11, 8)), 17);
  assert.equal(age('2008-12-08', new Date(2026, 11, 8)), 18);
});
