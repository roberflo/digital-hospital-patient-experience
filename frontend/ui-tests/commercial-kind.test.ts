// CPN-12: la pantalla de Recepción rotula un producto como «Producto», no como «Tratamiento».
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { kindLabel } from '../src/components/commercial-workspace.tsx';

test('CPN_12_a_product_is_labelled_product', () => {
  assert.equal(kindLabel('product'), 'Producto');
  assert.equal(kindLabel('consultation'), 'Consulta');
  assert.equal(kindLabel('treatment'), 'Tratamiento');
});
