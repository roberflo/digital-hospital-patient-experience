// docs/agent-menores.md MEN-6: la ficha del contacto lista sus dependientes como Hospital los responde ahora.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createElement as h } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { SWRConfig } from 'swr';
import { Dependents } from '../src/components/hospital-connection.tsx';

const contact = { id: 'k-1', name: 'Marta Sintética', phone: '50370000000', patientId: 'p-1' };
const render = (rows: object[]) =>
  renderToStaticMarkup(
    h(
      SWRConfig,
      { value: { provider: () => new Map(), fallback: { '/contacts/k-1/dependents': rows } } },
      h(Dependents, { contact: contact as never }),
    ),
  );

test('cada dependiente con su nombre de pila, fecha de nacimiento e insignia', () => {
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
  assert.match(html, /Luis · nació el 03\/05\/2015/); // la fecha que publica Hospital; la edad no se calcula en Recepción
  assert.doesNotMatch(html, /años/);
  assert.match(html, /Menor · tutor/);
  // false también es tutela retirada o un Hospital que no publica el campo: la insignia no afirma por qué.
  assert.match(html, /Ya no se agenda desde este teléfono/);
  assert.doesNotMatch(html, /Cumplió 18/);
  assert.equal(html.match(/Desvincular/g)?.length, 2);
  assert.doesNotMatch(html, /Sintético|Prueba/); // sin apellidos: sólo el nombre de pila
});

test('sin dependientes no se muestra la sección', () => {
  assert.equal(render([]), '');
});
