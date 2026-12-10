import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { appointmentStateLabels } from '../src/lib/glossary.ts';

// D2-7 (decidida por el consejo … por delegación del dueño 2026-12-08): Hospital es la fuente; Recepción copia.
// La tabla canónica es `Hospital/docs/design/glosario-mostrador.md`; el mapa de Recepción no puede apartarse.
const CANONICAL: Record<string, string> = {
  booked: 'Programada',
  arrived: 'Llegó',
  'in-progress': 'En consulta',
  fulfilled: 'Consulta abierta',
  'no-show': 'No asistió',
  'not-recorded': 'Sin registrar',
  'cancelled-by-patient': 'Cancelada por el paciente',
  'cancelled-by-clinic': 'Cancelada por el hospital',
  'entered-in-error': 'Registrada en el paciente equivocado',
};

test('the state map is the glossary, word for word', () => {
  assert.deepEqual(appointmentStateLabels, CANONICAL);
});

function sources(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    return statSync(path).isDirectory() ? sources(path) : /\.(tsx?|ts)$/.test(name) ? [path] : [];
  });
}

// El código de la UI sin comentarios: lo vetado sólo cuenta donde lo lee una persona.
const visible = (path: string) =>
  readFileSync(path, 'utf8')
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/^\s*\/\/.*$/gm, '');

const BANNED: ReadonlyArray<readonly [RegExp, string]> = [
  [/'Presente'|>Presente</, '«Presente» como estado: es «Llegó»'],
  [/\bCompras\b/, '«Compras»: es «Cobros»'],
  [/\bpor hospital\b/, '«por hospital» sin artículo: es «por el hospital»'],
  [/\bAtendida\b/, '«Atendida» como estado: es «Consulta abierta»'],
  [/['"`>]\s*(Cancelada por paciente)/, '«Cancelada por paciente»: es «por el paciente»'],
  // Trato de usted hacia el personal (D2-7). Los mensajes al paciente viven en el backend, no en `src/`.
  [
    /\b(tu|tus|Tu|Tus|puedes|Puedes|tienes|necesitas|quieres|estás|Estás|eres|Tú)\b/,
    'forma de tú: es «su», «puede», «tiene»…',
  ],
  [
    /\b(Elige|Selecciona|Revisa|Vuelve|Escribe|Conecta|Inicia sesión|Vincula|Pulsa|Comprueba|Agrega)\b/,
    'imperativo de tú: es «Elija», «Seleccione», «Revise»…',
  ],
  // Defecto 21: lo que la guarda dejaba pasar — «Inténtalo», «Recarga», «Apágalos si los pulsas…».
  [
    /\b(Inténtalo|inténtalo|Recarga|recarga la|Actualiza|Corrige|Pide|Apágalos|Enciéndelos|pulsas|usas|vincúlalo)\b/u,
    'forma de tú: es «Inténtelo», «Recargue», «Apáguelos»…',
  ],
];

test('no banned term is spelled in the desk UI', () => {
  const found: string[] = [];
  for (const path of sources(join(import.meta.dirname, '..', 'src'))) {
    const text = visible(path);
    for (const [pattern, why] of BANNED) if (pattern.test(text)) found.push(`${path}: ${why}`);
  }
  assert.deepEqual(found, []);
});
