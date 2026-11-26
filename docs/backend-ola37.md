# Backend de la ola 37 — repetición, «Necesitan respuesta» y rastro con mensaje

Pendientes de backend de [ux-ola37.md](ux-ola37.md) (§Pendientes, revisión M-1). Plan:
[backend-ola37.plan.md](backend-ola37.plan.md). Estado: **aceptada** (criterios, cómo se prueba,
anti-criterios y preguntas marcadas).

## Lenguaje

- **Repetición**: un `POST /api/conversations/{id}/messages` con una `Idempotency-Key` que ya tiene
  un mensaje (`Message.RequestKey`). No es un envío: es pedir otra vez la respuesta del primero.
- **Responder**: un mensaje del equipo (`Sender = "human"`) que no volvió `failed`. En una
  conversación que atiende el agente (`Status = "agent"` con el agente del hospital encendido),
  también cuenta un mensaje del agente que no volvió `failed`.
- **La atienden personas**: `Status = "human"`, o `Status = "agent"` con el agente del hospital
  apagado (MR-46: nadie más responde).
- **Mensaje sin responder**: un mensaje del paciente (`Sender = "patient"`, `!IsHistory`) sin una
  respuesta posterior (`CreatedAt` mayor).
- **Necesita respuesta** (para quien consulta): la conversación no está resuelta ni pospuesta ni
  cerrada, y tiene un mensaje sin responder que (a) la atienden personas, o (b) quien consulta no ha
  leído (`ConversationRead.LastReadAt < Message.ReceivedAt`, el mismo criterio del contador de no
  leídos, `WhatsAppEndpoints.cs:100`).
- **Espera desde**: el `CreatedAt` del primer mensaje sin responder.

## Invariantes

- INV-1: una repetición no cambia la conversación (`Status`, `AssignedTo`, `State`, `Revision`),
  no escribe `Audit` ni `Activity`, y no llama a WhatsApp.
- INV-2: una repetición con otro texto o de otra conversación se rechaza (400 «Clave de envío
  reutilizada») sin cambiar nada (INV-5 de la bandeja: un envío rechazado no reasigna).
- INV-3: `needsReply` filtra en el servidor antes de `Skip/Take`: una conversación que espera
  aparece en la página 1 aunque haya cien más recientes que no esperan.
- INV-4: el filtro sólo restringe; nunca muestra una conversación de otro inquilino (filtro global
  `TenantRow`, `Models.cs:303`) ni a alguien que no la leería sin él.
- INV-5: `messageId` del feed es el `Activity.MessageId` ya guardado; leer el feed sigue sin
  escribir nada (INV-3 de `agent-trail.md`).

## Por ítem: migración, PHI, permisos, contrato

| Ítem | ¿Migración? | ¿PHI nueva expuesta? | ¿Cambio de permisos? | ¿Contrato con el frontend? |
|---|---|---|---|---|
| RB-1 | No: sólo cambia el orden en `WhatsAppEndpoints.SendMessage` (`WhatsAppEndpoints.cs:10-17`); usa `Message.RequestKey` y su índice único (`Models.cs:272`). | No: devuelve el mismo `Message` que el primer envío ya devolvió. | No: `TeamEndpoints.RequireEditable` (`TeamEndpoints.cs:27`) se sigue aplicando a la repetición, como hoy. | Igual forma (200 + `Message`); cambia el efecto: la repetición ya no reasigna ni audita. |
| RB-2 | No: lee `Messages` (índice `TenantId, ConversationId, CreatedAt`, `Models.cs:258`) y `ConversationReads` (`Models.cs:139`, índice `:252`). | No: filtra y ordena filas que la lista ya devuelve; no añade campos a `InboxRow`. | No: mismos lectores que `GET /conversations` (`WhatsAppEndpoints.cs:134`) y `/overview` (`CrmEndpoints.cs:46`). | Sí, aditivo: parámetro opcional `needsReply` en `GET /api/conversations` y campo `needsReply` en `/overview` (`OverviewCounts`, `CrmEndpoints.cs:173`). |
| RB-3 | No: `Activity.MessageId` ya existe (`Models.cs:83`). | No nueva: es el id opaco de un mensaje que el mismo lector ya lee en `GET /conversations/{id}/messages` (`WhatsAppEndpoints.cs:136`, sin más comprobación); no se pinta en pantalla. | No: mismo `RequireAuthorization` del feed (`ActivityFeed.cs:45`). | Sí, aditivo: `messageId` en `ActivityFeedItem` (`ActivityFeed.cs:6-8`). |

Ninguno necesita migración, expone PHI nueva ni cambia permisos: los tres se implementan.

## Criterios

| # | Criterio | Cómo se prueba |
|---|---|---|
| RB-1 | Repetir la clave de un envío devuelve el mensaje existente y deja la conversación, la auditoría y WhatsApp como estaban, aunque quien repite sea otra persona y la conversación haya cambiado de estado entre medias (INV-1). | `backend.Tests/InboxSendTests.cs` `RB1_a_replayed_key_returns_the_message_without_reassigning_or_auditing`, a través de `WhatsAppEndpoints.SendMessage` (el handler que registra `MapWhatsApp`): `staff-1` envía; se resuelve la conversación; un administrador repite la clave → mismo `Id`; `Status/AssignedTo/State/Revision` sin cambio; un solo `Audit` `message.sent` y es de `staff-1`; una sola llamada al doble de Kapso. |
| RB-1b | Repetir la clave con otro texto responde 400 y no reasigna (INV-2). | Mismo archivo, `RB1_a_key_reused_with_another_text_changes_nothing`: `ArgumentException` «Clave de envío reutilizada» y la conversación sin cambio. |
| RB-2 | `GET /api/conversations?needsReply=true` devuelve exactamente las conversaciones que necesitan respuesta para quien consulta, según la regla de §Lenguaje. | `backend.Tests/InboxListTests.cs` `RB2_needs_reply_follows_the_rule`, por `WhatsAppEndpoints.List`: una conversación por caso — personas sin respuesta (sí, aunque leída), personas con respuesta posterior (no), respuesta y luego paciente (sí), respuesta humana `failed` (sí), agente sin leer y sin responder (sí), agente leída (no), agente sin leer pero respondida por el agente (no), agente apagado y respondida por el agente (sí), resuelta / pospuesta (no), sólo historial (no). |
| RB-2b | Con el filtro, el orden es «quien más espera primero» (espera desde, ascendente) y se aplica antes de paginar (INV-3). | `RB2_longest_waiting_first_and_filtered_before_paging`: 100 conversaciones recientes que no esperan + dos que esperan desde hace 30 y 10 min → página 1 = las dos, la de 30 primero. |
| RB-2c | `/overview` publica `needsReply`: el mismo número que la lista filtrada para esa persona. | `RB2_overview_counts_what_the_filter_lists`, por `CrmEndpoints.Overview`. |
| RB-2d | En la bandeja, «Necesitan respuesta» es un conmutador (`aria-pressed`) que manda `needsReply=true`; la dirección `?view=inbox&needsReply=true` lo abre encendido y apagarlo lo quita de la dirección. | `server-tests/inbox-filters.test.ts` (`needsReplyFromUrl`); `ui-tests/ola37.test.ts` `RB_2_the_inbox_opened_with_needs_reply_starts_filtered`; e2e `tests/inbox-ux.spec.ts` RB-2 (**no corrida**). |
| RB-2e | La tarjeta «Esperando a tu equipo» muestra `overview.needsReply` y abre `/?view=inbox&needsReply=true` (enmienda R37-7, que abría `status=human`). La insignia de la barra lateral sigue con `human`. | `ui-tests/ola37.test.ts` `RB_2_waiting_for_the_team_opens_needs_reply` (sustituye a `R37_7_…`); e2e RB-2. |
| RB-3 | Cada paso del feed lleva `messageId` cuando su `Activity` lo tiene, y nada más del mensaje. | `backend.Tests/AgentTraceTests.cs` `RB3_a_step_publishes_the_message_it_belongs_to`, por `ActivityFeed.Read`: un paso `response` con el `MessageId` que guarda `ConversationService.Send` (`ConversationService.cs:21`) publica ese id; una nota sin mensaje publica `null`; el texto del mensaje no aparece en la respuesta. |
| RB-3b | En el rastro, un paso con `messageId` ofrece «Ver mensaje»: lleva el hilo a esa burbuja (`scrollIntoView`, `block: 'center'`; `behavior: 'auto'` con `prefers-reduced-motion: reduce`, `'smooth'` si no), le da el foco (`tabIndex=-1`) y la resalta 2 s. Bajo 1280 px (hoja modal) cierra la hoja primero. Si la burbuja no está entre los mensajes cargados o visibles, lo dice en un aviso. | `ui-tests/chat-panel.test.ts`: `RB_3_a_step_with_a_message_offers_ver_mensaje`, `RB_3_each_bubble_is_an_anchor`, `RB_3_reduced_motion_jumps_without_animation` (función pura `jumpBehavior`); e2e `tests/inbox-ux.spec.ts` RB-3 (**no corrida**). |

### Rojos (TDD)

Se pegan aquí antes de cada arreglo; ver §Rojo y verde por criterio.

## Anti-criterios

- Que una repetición reasigne, cambie `State`/`Revision`, audite un `message.sent` o pause al agente.
- Quitar `RequireEditable` a la repetición (sería cambiar permisos).
- Filtrar «Necesitan respuesta» en el cliente o después de paginar.
- Contar como respuesta un envío `failed`.
- Una migración, un índice nuevo o una tabla de «esperas».
- Publicar en el feed algo del mensaje además de su id (texto, estado distinto de `deliveryStatus`).
- Escribir `MessageId` en los pasos `agent_tool` (tocar `AgentRuntime*.cs`: anti-criterio de
  `agent-trail.md`; además `deliveryStatus` leería «received» del mensaje del paciente).
- Mostrar el GUID en pantalla.
- Guardar `needsReply` en las vistas guardadas (cambiaría `ViewFilters`, `ProductivityEndpoints.cs:4`).

## Preguntas

- **OQ-B1 — asumida.** En una conversación que atiende el agente, una respuesta del agente cuenta
  como respuesta; con el agente apagado, no (nadie la lee). Asunción: «necesita respuesta» es «el
  paciente espera a quien atiende». Si el dueño quiere sólo respuestas humanas en todos los casos,
  se cambia una condición en `WhatsAppEndpoints.NeedsReply` y el caso de la prueba.
- **OQ-B2 — asumida.** Pospuestas y resueltas (`State`) y cerradas (`Status = "closed"`) no
  necesitan respuesta; «Pendiente» sí. Asunción: posponer es «ahora no» decidido por el equipo.
- **OQ-B3 — asumida.** La tarjeta del Inicio cambia de número (`human` → `needsReply`, por persona
  porque incluye «sin leer por mí»); la barra lateral conserva `human`. Asunción: la tarjeta dice
  «esperando», no «asignadas a personas».
- **OQ-B4 — asumida.** Dos repeticiones exactamente simultáneas: la conversación se bloquea
  (`ConversationService.Lock`, reentrante) desde la comprobación de la clave hasta que el mensaje
  existe, así que la segunda ve la primera. Sin prueba concurrente determinista (un solo
  `DbContext` por prueba); lo cubre la estructura del lock.
- **OQ-B5 — asumida.** Los pasos `agent_tool` no tienen mensaje (no se toca `AgentRuntime`); «Ver
  mensaje» aparece en respuestas, entregas y recordatorios. Enlazar la herramienta con el mensaje
  del paciente que la provocó es S2 del rastro.

- **OQ-B6 — bloqueante, decide el dueño (M-4 de la revisión).** ¿Una respuesta en `uncertain` o en
  `sending` cuenta como respuesta? Hoy sí (sólo `failed` no cuenta). Escenario: recepción contesta,
  Kapso no confirma (`uncertain`, `ConversationService.cs:35`); la conversación sale de «Necesitan
  respuesta» aunque el paciente quizá no recibió nada, y nadie la vuelve a ver hasta que el paciente
  escriba otra vez. Si no cuenta, la conversación sigue en la lista hasta que alguien compruebe
  WhatsApp — pero el equipo podría reenviar un texto que sí llegó. Cambiarlo es una condición
  (`r.Status != "failed"`) en `WhatsAppEndpoints.Unanswered`.

### Fuera de alcance — bloqueantes del dueño

- **`reminderOptOutAt`** en el contacto: necesita migración y es política de mensajería.
- **Plantilla de reapertura tras 24 h**: depende del proveedor (Kapso/Meta) y de una plantilla
  aprobada.
- **Borrador ante `uncertain`**: decisión de producto (M-b de `ux-ola37.md`).

## Rojo y verde por criterio

Logs en el scratchpad de la sesión con prefijo `backend-be37-*` (backend) y salida de `npm run
test:ui` (web).

### RB-1

Rojo (`scripts/test-backend.sh` con filtro `InboxSendTests`, antes del arreglo) — falla porque la
repetición reasigna a quien repite y reabre, la razón del criterio:

```
RB1_a_replayed_key_returns_the_message_without_reassigning_or_auditing
   Assert.Equal() Failure: Values differ
Expected: Tuple ("human", "staff-1", "resolved", 3)
Actual:   Tuple ("human", "admin-2", "open", 5)
RB1_a_key_reused_with_another_text_changes_nothing
   Assert.Equal() Failure: Values differ
Expected: Tuple ("human", "staff-1", "resolved", 3)
Actual:   Tuple ("human", "admin-2", "open", 5)
Failed!  - Failed:     2, Passed:     8, Skipped:     0, Total:    10
```

Verde (`InboxSendTests|InboxWorkflowTests|MessageRecoveryTests`):

```
Passed!  - Failed:     0, Passed:    45, Skipped:     0, Total:    45
```

### RB-2

Rojo backend (`InboxListTests`, con `needsReply` y `OverviewCounts.NeedsReply` ya declarados pero
sin regla: el rojo es el filtro, no la compilación):

```
Failed InboxListTests.RB2_needs_reply_follows_the_rule
   Assert.Equal() Failure: Collections differ
Expected: [92a501be-…, 9c51d3b2-…, 9edc1a36-…, aa57df36-…]
Actual:   [279f4ffa-…, 30e88cef-…, 4242dd55-…, 61d4aedf-…, 76ec4fec-…, ···]
Failed InboxListTests.RB2_overview_counts_what_the_filter_lists
   Assert.Equal() Failure: Values differ
Expected: 2
Actual:   3
Failed InboxListTests.RB2_longest_waiting_first_and_filtered_before_paging
Expected: [39058b88-…, 62b4e004-…]
Actual:   ListSelectIterator<InboxRow, Guid> [baf7f2e0-…, 765ebbb1-…, 47039040-…, ···]
Failed!  - Failed:     3, Passed:    14, Skipped:     0, Total:    17
```

Rojo web (`npm run test:ui`):

```
✖ RB_2_waiting_for_the_team_opens_needs_reply
  + '/?view=inbox&status=human'
  - '/?view=inbox&needsReply=true'
✖ RB_2_the_inbox_opened_with_needs_reply_starts_filtered
  AssertionError: The input did not match the regular expression /<button[^>]*aria-pressed="true"[^>]*>Necesitan respuesta</
```

`needsReplyFromUrl` (`server-tests`) se escribió con la función: verde desde el principio, queda como
regresión.

Verde: `InboxListTests|SecurityTests|PlatformOwnerTests` →
`Passed!  - Failed:     0, Passed:   167, Skipped:     0, Total:   167`; `test:ui` 38/38,
`test:server` 51/51.

### RB-3

Rojo backend (`AgentTraceTests.RB3`, con `ActivityFeedItem.MessageId` declarado y publicado como
`null`):

```
Failed AgentTraceTests.RB3_a_step_publishes_the_message_it_belongs_to
   Assert.Equal() Failure: Values differ
Expected: 0a22083e-4e86-4ca5-bd93-b03cea153d6f
Actual:   null
Failed!  - Failed:     1, Passed:     0, Skipped:     0, Total:     1
```

Rojo web (`npm run test:ui`, con `messageAnchor`/`jumpBehavior` exportadas como esbozo para que el
rojo fuera de aserción y no de importación —el primer intento falló con «does not provide an export
named 'jumpBehavior'», que no cuenta—):

```
✖ RB_3_a_step_with_a_message_offers_ver_mensaje   undefined !== 1
✖ RB_3_each_bubble_is_an_anchor                   + 'm-1'  - 'mensaje-m-1'
✖ RB_3_reduced_motion_jumps_without_animation     'smooth' !== 'auto'
```

Verde: suite completa de backend (abajo); `test:ui` 41/41.

## Gates (2026-11-26, rama `be/ola37-recepcion`)

| Gate | Resultado |
|---|---|
| Backend completo (`scripts/test-backend.sh`, PostgreSQL temporal) | `Passed!  - Failed:     0, Passed:  1648, Skipped:     0, Total:  1648` |
| `npm run typecheck` · `npm run lint` | limpios |
| `npm run test:server` | 51/51 |
| `npm run test:ui` | 41/41 |
| e2e `tests/inbox-ux.spec.ts` RB-2 y RB-3 | **no corridos**: el stack en ejecución tiene el backend anterior |

## Revisión adversaria (2 Important, 7 Minor, nits)

| # | Qué cambió | Rojo | Verde |
|---|---|---|---|
| I-1 | La bandeja abierta con `needsReply=true` arranca con todos los estados y sin el filtro de número propio (`needsReply` se suma a los parámetros que mandan sobre MR-45; enmienda en `mejoras-revision-2026-10.md`): lee lo mismo que cuenta `/overview`. El ayudante `inbox()` de `ui-tests/ola37.test.ts` ya no escribe a mano `state=open` con `needsReply`. Caso `pending` en `RB2_needs_reply_follows_the_rule`; `RB2_overview_counts_what_the_filter_lists` compara con la lectura exacta de la UI (con `pending` y `resolved`). Comentario de `dashboard-view.tsx` corregido. | `RB_2_I1_needs_reply_reads_what_the_card_counts_every_state`: `The expression evaluated to a falsy value … .includes('No pudimos cargar las conversaciones')` (la lectura iba con `state=open`). Backend: el caso `pending` y el recuento pasaron a la primera (la regla ya incluía `pending`; el desajuste era de la UI): quedan como regresión. | ✔ ui; ✔ backend |
| I-2 | e2e R37-7 restaurado con `page.goto('/?view=inbox&status=human')` («Personas», `status=human` al servidor, «Todas» lo quita de la dirección), junto al de RB-2, que ahora afirma que viaja `needsReply=true` sin `state` ni `channelId` y con `assignment=all`. | — | e2e **no corrido** (stack ocupado) |
| M-1 | `ConversationService.Send` recibe `audit` y guarda el `Audit` en el mismo `SaveChanges` que el mensaje, antes de llamar a WhatsApp; `SendMessage` y `SendMedia` ya no auditan después. | `RB1_the_send_is_audited_before_whatsapp_is_called`: `Expected: [True] Actual: [False]` | ✔ |
| M-2 | Anotado en Riesgos del plan; no se cambia. | — | — |
| M-3 | Repetición y clave con otro texto afirman además «sin `Activity`, sin `Audit` nuevos» (recuento en otro contexto) y una sola llamada a Kapso; caso nuevo: clave de otra conversación → 400 sin el mensaje ajeno ni cambios; prueba concurrente con dos `CrmDb` (`h.NewContext()`) contra el mismo Postgres desechable y `Task.WhenAll`. | Las tres pasaron a la primera sobre `c491df3`: el arreglo de RB-1 ya las cubría (la concurrente confirma OQ-B4). Quedan como regresión. | ✔ |
| M-4 | OQ-B6 abierta como bloqueante del dueño, sin cambio. | — | — |
| M-5 | Caso `pending` (ver I-1). | — | ✔ |
| M-6 | Comentario `ponytail:` sobre `Unanswered` y párrafo en Riesgos del plan. | — | — |
| M-7 | Burbuja con `focus-visible:ring-2 focus-visible:ring-ring`. | `RB_3_M7_the_focused_bubble_shows_its_focus`: `The input did not match the regular expression /focus-visible:ring-2/` | ✔ ui |
| Nit | Un segundo «Ver mensaje» cancela el temporizador y el resaltado anteriores. | — (temporizador del DOM: sin prueba de nodo) | tsc/lint |
| Nit | Predicado de filtro y orden compartido: `Unanswered(db, agentOn)` es un `IQueryable<Message>` que EF inserta en las dos consultas (más corto que dos copias; el «lo atiende el agente» pasa a una subconsulta sobre `Conversations`). | — | ✔ backend (mismas pruebas RB-2) |

Gates tras la revisión: backend completo
`Passed!  - Failed:     0, Passed:  1651, Skipped:     0, Total:  1651` (+3: las pruebas nuevas de
M-1 y M-3); typecheck y lint limpios; `test:server` 51/51; `test:ui` 43/43; e2e no corridos.
