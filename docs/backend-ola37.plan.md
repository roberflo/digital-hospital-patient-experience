# Plan — backend de la ola 37

Spec: [backend-ola37.md](backend-ola37.md). Un commit por ítem, regresión primero.

## Pasos

1. **RB-1** (`fix(bandeja)`).
   - Rojo: `InboxSendTests.RB1_*` (helper `Post` con usuario opcional).
   - Verde: en `WhatsAppEndpoints.SendMessage`, con el lock del equipo y el de la conversación,
     `RequireEditable` y luego buscar la clave; si existe, soltar locks y devolver el mensaje (400
     si es de otra conversación o con otro texto) sin tocar nada. Si no existe, lo de hoy, pero el
     lock de la conversación se mantiene hasta que `Send` (reentrante) crea el mensaje; el del
     equipo se suelta antes del envío a WhatsApp (orden equipo → conversación, como `SetAttention`).
2. **RB-2** (`feat(bandeja)`).
   - Rojo: `InboxListTests.RB2_*` (helper `NeedsReply()` que pasa `needsReply: true`).
   - Verde backend: `WhatsAppEndpoints.NeedsReply(query, db, subject, agentOn)` y
     `LongestWaiting(...)`; `List` gana `bool? needsReply` (último parámetro, opcional) y, activo,
     filtra y ordena antes de `Skip/Take`; `Overview` recibe `CurrentUser` y publica `NeedsReply`.
   - Frontend: `needsReplyFromUrl` en `lib/inbox-filters.ts`; conmutador en `inbox-view.tsx`
     (fuera de «Más filtros», junto al disparador), limpia la dirección al apagarse, se apaga con
     «Limpiar filtros» y al aplicar una vista; tarjeta del Inicio → `needsReply`.
   - Pruebas: `server-tests` y `ui-tests` (rojo de la tarjeta y del conmutador); e2e R37-7 → RB-2.
3. **RB-3** (`feat(bandeja)`).
   - Rojo: `AgentTraceTests.RB3_*`; `ui-tests/chat-panel.test.ts` `RB_3_*`.
   - Verde: `MessageId` en `ActivityFeedItem`; `Event.messageId`; `EventCard` con `onMessage`;
     `TrailSteps`/`AgentTrail` lo pasan; burbuja con `id="mensaje-<id>"`, `tabIndex={-1}`;
     `showMessage(id)` + `jumpBehavior(reduced)`; en modal se cierra la hoja y el salto ocurre en
     `onCloseAutoFocus` (que no devuelve el foco al disparador).
   - e2e RB-3 en `tests/inbox-ux.spec.ts` (no corrida).
4. Suite de backend completa bajo el candado; gates de frontend; `docs/verification.md`.

## Prueba por criterio

| Criterio | Prueba |
|---|---|
| RB-1, RB-1b | `InboxSendTests.RB1_a_replayed_key_returns_the_message_without_reassigning_or_auditing`, `RB1_a_key_reused_with_another_text_changes_nothing` |
| RB-2, RB-2b, RB-2c | `InboxListTests.RB2_needs_reply_follows_the_rule`, `RB2_longest_waiting_first_and_filtered_before_paging`, `RB2_overview_counts_what_the_filter_lists` |
| RB-2d, RB-2e | `server-tests/inbox-filters.test.ts`, `ui-tests/ola37.test.ts` `RB_2_*`, e2e RB-2 |
| RB-3 | `AgentTraceTests.RB3_a_step_publishes_the_message_it_belongs_to` |
| RB-3b | `ui-tests/chat-panel.test.ts` `RB_3_*`, e2e RB-3 |

## Riesgos

- **Coste de la consulta** de RB-2: dos subconsultas correlacionadas sobre `Messages` por
  conversación, apoyadas en el índice `(TenantId, ConversationId, CreatedAt)`. Medir antes de
  escalar a hospitales con decenas de miles de conversaciones abiertas.
- **El lock de la conversación durante la llamada a WhatsApp** en RB-1: ya ocurría dentro de
  `Send`; sólo se amplía al tramo de reasignación. El del equipo se suelta antes.
- **M-2 (ya existía, no se arregla):** `SendMessage` toma el candado de equipo (`t.Id`) antes del de
  la conversación; un segundo envío a la misma conversación espera el de la conversación con el de
  equipo en la mano, así que, mientras dura la llamada a Kapso del primero, bloquea también a
  cualquier otra operación que pida el candado de equipo (asignar, tomar). Arreglo posible: tomar
  primero el de la conversación sólo para la comprobación de la clave; cambia el orden de candados y
  pide su propio análisis de interbloqueos.
- **M-6, techo de la consulta:** `NeedsReply` y `LongestWaiting` cuestan en proporción a los mensajes
  de las conversaciones no resueltas (subconsulta `NOT EXISTS` por mensaje del paciente), tanto en la
  lista filtrada como en cada lectura de `/overview` (que el Inicio sondea). Camino de mejora: columna
  desnormalizada «espera desde» en `Conversation`, mantenida por el webhook y por `Send` (migración).
  `EXPLAIN ANALYZE` pendiente de una base con volumen real.
- **Cambio de número en la tarjeta del Inicio** (OQ-B3): quien comparaba con la barra lateral verá
  cifras distintas.
- e2e no corridos: el stack en ejecución tiene el backend viejo.

## Lo que NO se hace

- `reminderOptOutAt`, plantilla de reapertura, borrador ante `uncertain` (dueño).
- `MessageId` en pasos `agent_tool` (OQ-B5).
- `needsReply` en vistas guardadas.
- Índices o migraciones.
