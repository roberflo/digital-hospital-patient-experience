# Oficio UX, ola 2 — equipo L (mostrador y Recepción sin fricción)

Plan: `Hospital/docs/plans/oficio-ux.plan.md` §2c y §6. Todas estas decisiones son **decididas por el consejo (PO,
arquitecto, QA) por delegación del dueño 2026-12-08**, salvo D2-2 y D2-6, que el dueño decidió el 2026-12-09.

## D2-7 — glosario, trato y hora (Recepción copia a Hospital)

Fuente: `Hospital/docs/design/glosario-mostrador.md` (`agenda.status.*` de Hospital). Hospital no se toca.

| # | Criterio | Cómo se prueba |
|---|---|---|
| G7-1 | El mapa de estados de la cita es el del glosario, palabra por palabra («Llegó», «Consulta abierta», «Cancelada por el paciente», «Cancelada por el hospital»); una sola tabla (`src/lib/glossary.ts`) en el calendario y en el historial de citas del paciente. | `server-tests/glossary.test.ts` (paridad). |
| G7-2 | 0 términos vetados en Recepción: «Presente» como estado, «Compras», «Atendida» como estado, «por hospital» sin artículo, «por paciente» sin artículo. | `server-tests/glossary.test.ts` (grep sobre `src/`). |
| G7-3 | Hora de 24 h HH:MM en cualquier idioma del navegador: `inZone` fija `hourCycle: 'h23'` («21:30», nunca «9:30 p. m.»; medianoche «00:05»). Enmienda la expectativa de MR-23 en `format.test.ts` y `crm.spec.ts`, que fijaban el reloj de 12 horas. | `server-tests/format.test.ts`, `tests/crm.spec.ts` (MR-23). |
| G7-4 | Trato de **usted** hacia el personal en toda la interfaz de `src/`. Los mensajes y plantillas de WhatsApp **al paciente** no se tocan (viven en el backend). | `server-tests/glossary.test.ts` (grep de formas de tú sobre `src/`); las expectativas de `tests/*.spec.ts` que citan los textos se actualizaron (Playwright sin correr). |

## D2-13 — bandeja: «Resolver N» en lote y vistas de fábrica

`SavedInboxViews` ya existe y **no se reconstruye**.

| # | Criterio | Cómo se prueba |
|---|---|---|
| B13-1 | Dos vistas de fábrica sin persistencia, «Mías abiertas» y «Sin asignar», en el selector de vistas (grupo «De fábrica»); son filtros, nunca filas guardadas. | `server-tests/inbox-batch.test.ts` (vistas); `tests/inbox-ux.spec.ts` «D2-13 the factory views…». |
| B13-2 | «Resolver N» sobre la misma selección de la bandeja, con la llamada de estado existente (`PATCH /conversations/{id}/workflow`), una por conversación y en serie, **sin diálogo**. | `server-tests/inbox-batch.test.ts` (en serie, revisión propia, fallo parcial). |
| B13-3 | Las conversaciones con un mensaje entrante sin leer, o posterior a la carga que la persona vio, **no se resuelven**; el aviso dice cuántas quedaron. | `server-tests/inbox-batch.test.ts` (exclusión, `resolvedLine`). |
| B13-4 | El aviso trae «Deshacer», que las reabre (las mismas, con la revisión que dejó el resolver). | `server-tests/inbox-batch.test.ts` (undo). |
| B13-5 | **Resolver 10 conversaciones en 3 acciones o menos** (seleccionar las visibles, «Resolver 10», «Deshacer»). | `tests/inbox-ux.spec.ts` «D2-13 resolve the visible conversations in three actions…» — escrito, **sin correr**: necesita el Keycloak real. |

Anti-criterio: no reconstruir `SavedInboxViews`. La selección sigue siendo del administrador (`managesTeam`).

## G-4 — una sola agenda dueña: Hospital

«Llegó», «No vino», reasignar, «Abrir consulta» y «Cobrar» existen sólo en Hospital; Recepción conserva `create`,
`reschedule` y `cancel` (nacen de la conversación) y cada fila enlaza en 1 clic a `/agenda?day=…&appointment=<id>` (K-4).
Retirar el calendario de Recepción es una pregunta al dueño, no bloqueante.

| # | Criterio | Cómo se prueba |
|---|---|---|
| G4-1 | La guarda lee el camino real de envío: `calendar-view.tsx` sólo manda `action` ∈ {`create`, `reschedule`, `cancel`}. | `ui-tests/ola-ux2-l.test.ts` «G4_the_desk_calendar_only_sends…» (mutada con `'arrive'` falla). |
| G4-2 | 0 controles de asistencia o cobro en las filas, y el 100 % de las filas lleva el enlace K-4. | «G4_a_row_has_no_attendance_or_charge_control…». |
| G4-3 | E2E vivo Recepción→Hospital con la cita resaltada, caso sin permiso y caso de otra clínica (404). | Pendiente de stack. |

## D2-6 — «Añadir este WhatsApp al expediente» (opción A, dueño 2026-12-09)

Un formulario POST (cuerpo, nunca URL) lleva el teléfono del contacto vinculado a `Hospital/api/patients/contact-handoff`;
Hospital lo sella (cookie `httpOnly`, 2 min) bajo un id opaco y abre «Editar datos» con el número puesto; la persona
guarda allí con su permiso y su auditoría. Recepción no escribe el expediente. Prueba: `ui-tests/ola-ux2-l.test.ts`
«D2-6…» y, en Hospital, `app/api/patients/contact-handoff/__tests__/route.test.ts`.

## Pendiente (D2-5)

D2-5 (método de pago) **no es del equipo L** y queda para el equipo K, después de M-6.
