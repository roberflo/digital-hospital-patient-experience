/**
 * D2-7 (decidida por el consejo … por delegación del dueño 2026-12-08) — el glosario del mostrador.
 *
 * Hospital es la fuente (`agenda.status.*` de su `es.json`); Recepción COPIA. La tabla canónica y sus
 * anti-criterios viven en `Hospital/docs/design/glosario-mostrador.md`; `server-tests/glossary.test.ts` falla
 * si este mapa se aparta de ella.
 */
export const appointmentStateLabels: Record<string, string> = {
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
