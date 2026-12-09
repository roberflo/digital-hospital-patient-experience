# Avisar al paciente cuando la clínica cancela o mueve su cita (D5 · parte 2, AVC)

> **Integración en `main` (2026-12-09, rama `integra/rec-solido`).** Por decisión del dueño, de D5 entra en `main` sólo lo sólido; la
> lógica de conversación del agente sobre menores y urgencias queda **exactamente como en `origin/main` `50a99eb`** hasta la **ola dedicada de conversación con menores y urgencias** (decisión del dueño 2026-12-09).
> **Entra:** RCT (plantillas desde la bandeja), AVC (avisos de cambio y cancelación, con la transacción adopción de línea base + INSERT
> del aviso, y BAJA que retira también los avisos), SRV-1…SRV-12 (servicio y sillón, `serviceId`, huecos consecutivos), RCT-18 (aviso
> de asistente: es texto del envío, no cambia el ruteo; en un traspaso urgente el número sigue primero), la migración
> `20261209050452_D5AppointmentNotices` (co-firmada 2026-12-08) y EVD-0…EVD-4 (`dental-001…004`, `alcance-111`).
> **Queda fuera** (en `origin/feat/d5-recontacto`, para esa ola): SRV-13 (menor declarado ⇒ persona), SRV-14 (señales dentales de
> urgencia en `NamesEmergency`), SRV-15 (`AgentGuard.Triage`, salida C con «¿Es una emergencia?» abierta), el turno que ya no corta un
> mensaje `system`, `AgentGuard.OtherError`, `AgentTriageTests`, sus filas de `AgentGuardTests`/`AgentWaitingTests`, el caso de
> SRV-14 en `AgentDisclosureTests` y los evals EVD-5…EVD-9 (`dental-005…009`). Motivo: cambian cómo `AgentRuntime` decide
> urgencia/menor/terceros; ninguna pieza que entra depende de ellas. `AgentRuntime.cs`, `AgentGuard.cs` y
> `AgentRuntime.Tools/Proposals/Menus.cs` difieren de `main` sólo en servicio (SRV), «persona» sin mayúsculas (RCT-18), el texto de
> BAJA (OQ-D5-2) y el cierre de recetas MEN-17 de D4; `Inbound`, `NamesEmergency`, `ForSomeoneElse`, el turno y la pregunta de
> emergencia son los de `main`, y sus pruebas (MR-35, urgencias, registro de menores, terceros) pasan sin cambios.

Ola D5 de `Hospital/docs/plans/clinica-dental-operable.plan.md`. Petición: «avisar al paciente cuando la
clínica cancela o mueve su cita en Hospital (hoy sólo se anulan los recordatorios)». Partes hermanas:
[recontacto-con-plantilla.md](recontacto-con-plantilla.md) (RCT) y [agendar-por-servicio.md](agendar-por-servicio.md)
(SRV). Contrato con Hospital: `Hospital/docs/features/17-agenda-y-citas/recepcion-d5-contrato.spec.md`
(HD5). Medido en Recepción `origin/main` `50a99eb` y Hospital `origin/main` `245732a1`. Plan:
[d5-recontacto.plan.md](d5-recontacto.plan.md).

## Lo que ya existe

**No hace falta un evento nuevo de Hospital: el dato ya viaja por un contrato existente.**

- **Recepción ya relee a Hospital por paciente.** `AppointmentReminderService.Sync`
  (`backend/AppointmentReminders.cs:68-128`), dentro del candado `ReminderRules.LockId(tenant)`, recorre
  los contactos con `PatientId` y `ReminderConsentAt` y, por cada uno, llama
  `HospitalClient.GetPatientAppointmentRangeAsync` (`backend/Integrations/HospitalClient.cs:84-89`:
  verifica el teléfono con `GetVerifiedPatientAsync` y lee `GET v1/agenda/patients/{patientId}?from&to`,
  máximo 31 días) **con la cuenta de servicio** (el worker nunca usa `AsUser`). Hoy pide sólo
  `[hoy, hoy+2]`, filtra `booked` y, si una cita pendiente desapareció o cambió de inicio, cancela su
  recordatorio con «La cita cambió o ya no está programada en Hospital» (`:104-105`). **Nada avisa al
  paciente.**
- **Hospital publica quién canceló.** `GET v1/agenda/patients/{id}` devuelve **todas** las citas del
  rango, sin filtro de estado (`AppointmentRepository.GetPatientScheduledForDaysAsync`, sin `Where` de
  estado; `GetPatientAgendaQueryHandler.cs:30-37`), con `status` en el vocabulario de
  `AgendaWireVocabulary.ToWire` (`Hospital.Scheduling.Endpoints/Contracts/AgendaContracts.cs:65-76`):
  `booked`, `arrived`, `fulfilled`, `cancelled-by-patient`, **`cancelled-by-clinic`**, `no-show`,
  `not-recorded`, `entered-in-error`. El paciente que cancela por el agente llega como
  `patient-requested` ⇒ `cancelled-by-patient` (`HospitalEndpoints.cs:73`, `AgentRuntime.Proposals.cs`).
- **Hospital ya tiene la lista «por avisar».** `Appointment.NoticeState`
  (`Hospital.Scheduling.Domain/Appointment.cs:232-248`) vale `to-call` en cuanto la **clínica** cancela,
  `notified` / `no-contact-details` cuando un autor lo registra con `POST v1/agenda/{id}/notice`
  (`AgendaController.cs:615-636`, `RecordNoticeCommandHandler`), y `null` para todo lo demás
  (`RecordNotice` rechaza una cita no cancelada por la clínica con
  `scheduling.notice_requires_clinic_cancellation`). Lo pinta la vista del día (`AgendaRowResponse.NoticeState`)
  para el mostrador, que llama por teléfono. **El `PatientAgendaRowResponse` no lo publica** (es el hueco
  que cierra HD5-1).
- **Una reprogramación conserva el id** y cambia `scheduledStart` (`Appointment.Reschedule`, evento
  `Rescheduled`, `Appointment.cs:437-446`). Hospital **no publica quién movió** ni si fue a petición del
  paciente. Recepción sí sabe cuándo movió ella (`HospitalEndpoints.cs:76-78`, `AgentRuntime.Proposals.cs:240`).
- **Envío de plantilla del worker:** ver «Lo que ya existe» de RCT; `Dispatch` (`AppointmentReminders.cs:168-214`)
  relee Hospital justo antes de enviar, guarda el intento antes de la E/S y nunca reintenta.
- Estados de entrega por webhook: `delivered` / `read` / `failed` (`WhatsAppEndpoints.cs:263,294`).

## Lenguaje

**Aviso de cambio**: plantilla que Recepción envía sola al paciente cuando Hospital muestra que **la
clínica** canceló su cita (`cancelled-by-clinic`) o que su cita **cambió de inicio** sin que Recepción
la moviera. **Línea base**: el último inicio que Recepción vio de una cita; sin línea base no hay
«cambio», sólo «primera vez vista».

## Invariantes

- INV-AVC-1: como mucho **un** aviso por hecho: (cita, `cancelled`, inicio cancelado) o (cita, `moved`,
  inicio anterior, inicio nuevo). Ante duda, `uncertain` y una persona; nunca un segundo envío automático.
- INV-AVC-2: nunca se avisa una cancelación que no sea `cancelled-by-clinic`, ni una cita cuyo
  `noticeState` en Hospital ya no sea `to-call` (el mostrador ya avisó o dijo que no hay cómo).
- INV-AVC-3: nunca se avisa un cambio de inicio hecho desde Recepción (agente o mostrador), ni siquiera
  si la pasada del worker cae entre la respuesta de Hospital y el registro local.
- INV-AVC-4: el aviso lleva sólo hospital, fecha y hora (ni doctor, ni servicio, ni motivo).
- INV-AVC-5: Hospital se relee **justo antes** de enviar; si la cita ya no está en el estado que motiva
  el aviso, no sale nada.
- INV-AVC-6: sin autorización (OQ-D5-2; hoy `ReminderConsentAt`), sin canal activo o con el inquilino en
  modo `reminders` (número general), no sale nada.

## Plantillas (propuestas; texto final sujeto a Meta)

`UTILITY`, `NAMED`, `es`, `BODY` + `FOOTER` «Si no deseas recibir estos mensajes, responde BAJA.», sin botones.

| Nombre | Cuerpo | Parámetros |
|---|---|---|
| `recepcion_cita_cancelada_v1` | «Hola, tu cita en *{{hospital}}* del {{fecha}} a las {{hora}} fue cancelada por la clínica. Responde a este mensaje para elegir otra fecha.» | `hospital`, `fecha`, `hora` (inicio cancelado) |
| `recepcion_cita_movida_v1` | «Hola, tu cita en *{{hospital}}* cambió. Ahora es el {{fecha}} a las {{hora}}. Si no te queda bien, responde a este mensaje.» | `hospital`, `fecha`, `hora` (inicio nuevo) |

## Criterios

Backend por `AppointmentReminderService.Sync`/`Dispatch` (o el servicio hermano que decida `arquitecto`,
siempre bajo el mismo candado por inquilino) con `HospitalClient` y `KapsoClient` reales sobre
`HttpMessageHandler` simulados que registran ruta, cuerpo y orden (como
`AgentIntegrationTests.ReminderSyncDetectsHospitalChangesAndNeverDuplicates`, `:296`), Postgres de
pruebas de `backend.Tests`. La fixture de Hospital simulado devuelve filas con la forma **real** de
`PatientAgendaRowResponse` más `noticeState` de HD5-1.

| N.º | Criterio | Cómo se prueba |
|---|---|---|
| AVC-1 | Existen `cita_cancelada_v1.json` y `cita_movida_v1.json` en `integrations/kapso/templates/`; el validador de RCT-1 (extendido) las acepta con exactamente `hospital`, `fecha`, `hora` y `BAJA` en el pie, y rechaza cualquier otra forma. | Teoría en el mismo fichero de RCT-1 sobre los JSON del repo y sus mutaciones. |
| AVC-2 | Cancelación por la clínica: con una cita futura del contacto en `cancelled-by-clinic` y `noticeState = "to-call"`, la pasada crea **un** aviso `cancelled` pendiente y el despacho envía `recepcion_cita_cancelada_v1` con el inicio cancelado en la zona del hospital, al canal de recordatorios (`ReminderChannelId`), dentro de la conversación (contacto, canal), como `Message{Sender="system", Type="template"}`. | Prueba nueva: Hospital simulado con esa fila; assert de un `POST …/messages` con `template.name` y los tres parámetros; `Message` y `Activity{Kind="appointment_notice"}`. Ejercita `Sync` y `Dispatch` reales. |
| AVC-3 | Nunca aviso de cancelación para `cancelled-by-patient`, `entered-in-error`, `no-show`, `not-recorded`, ni para `cancelled-by-clinic` con `noticeState` `notified` o `no-contact-details` (INV-AVC-2). | Teoría nueva, una fila por estado; assert: cero filas de aviso y cero `POST …/messages`. |
| AVC-4 | Un paciente que cancela desde el agente o desde el botón del recordatorio (`patient-requested`) **no** recibe aviso de cancelación. | Prueba de recorrido: `AgentRuntime.Run` con propuesta `CANCELAR` confirmada contra el Hospital simulado (que pasa la cita a `cancelled-by-patient`), y luego `Sync` + `Dispatch`; cero plantillas. |
| AVC-5 | Cambio de inicio hecho fuera de Recepción: una cita con línea base `S1` que Hospital devuelve `booked` con inicio `S2 ≠ S1` (futuro) genera **un** aviso `moved` con `S2` y el despacho envía `recepcion_cita_movida_v1` con `S2`. La línea base pasa a `S2`. | Prueba nueva en dos pasadas: la primera ve `S1` (sin aviso, AVC-7), la segunda `S2`. Assert de un envío con fecha y hora de `S2`. |
| AVC-6 | Cambio hecho desde Recepción (INV-AVC-3): reprogramar por `POST /api/hospital/appointments` (`action=reschedule`) o por la propuesta del agente **no** genera aviso, incluida la carrera en que `Sync` corre mientras Hospital ya respondió al `reschedule` pero Recepción no ha guardado. | Dos pruebas: (a) mostrador y agente, seguidos de `Sync`; (b) el Hospital simulado ejecuta `Sync` del mismo inquilino **dentro** del handler del `POST …/reschedule` antes de responder. Assert: cero filas `moved`. |
| AVC-7 | Sin línea base no hay aviso de cambio: la primera vez que Recepción ve una cita (contacto recién autorizado, primer despliegue, cita creada en Hospital) sólo registra la línea base. Una cancelación por la clínica **sí** se avisa la primera vez que se ve (no depende de línea base: la decide `noticeState`). | Prueba nueva: primera pasada con una `booked` y una `cancelled-by-clinic`/`to-call`; un solo aviso (`cancelled`) y una línea base. |
| AVC-8 | No dos veces (INV-AVC-1): repetir `Sync` y `Dispatch` N veces, reiniciar el proceso entre medias o tener dos workers no produce un segundo envío para el mismo hecho de INV-AVC-1; un índice único en la base lo garantiza, no sólo el código. `S1→S2→S3→S2` produce tres avisos (uno por movimiento), porque el paciente debe saber que volvió a `S2`. | Prueba nueva con dos `AppointmentReminderService` sobre la misma base y el índice comprobado con un `INSERT` duplicado que falla. |
| AVC-9 | Relectura antes de enviar (INV-AVC-5): si entre la pasada y el despacho la cita volvió a `booked`, cambió otra vez de inicio, el mostrador marcó `notified`, o el inicio ya pasó, el aviso queda `cancelled` con motivo y no sale. | Teoría nueva: el simulado cambia la fila entre `Sync` y `Dispatch`. |
| AVC-10 | Tras un envío cuyo mensaje llega a `delivered` o `read` por webhook, Recepción registra en Hospital `POST v1/agenda/{id}/notice {"state":"notified"}` con la cuenta de servicio, una sola vez, y la lista «por avisar» del mostrador lo refleja. Si queda `failed`/`uncertain`, o no llega a `delivered`, **no** se registra nada en Hospital (el mostrador sigue viendo «por llamar») y queda una `Activity` para la bandeja. Un 400 `scheduling.notice_requires_clinic_cancellation` (la cita cambió) se anota y no se reintenta. Sólo aplica a cancelaciones. | Prueba nueva: webhook real de estado (`/webhooks/kapso` con `statuses[].status="delivered"`) y siguiente pasada; assert de exactamente un `POST …/notice` en el Hospital simulado. Variante `failed`: cero. Del lado de Hospital, HD5-2. |
| AVC-11 | Autorización, canal y modo (INV-AVC-6): sin `ReminderConsentAt`, tras `BAJA`, con el canal desactivado, con `RemindersEnabled = false`, sin `REMINDERS_SEND_ENABLED=true`, sin el interruptor del inquilino `ChangeNoticesEnabled` (AVC-13) o en un inquilino `Mode = "reminders"`, no se crea ni se envía nada. | Teoría nueva, un caso por condición; cero `POST …/messages`. |
| AVC-12 | Horizonte: se miran citas con inicio en `[ahora, hoy+30]` (Hospital admite 31 días); una cita pasada o que empieza en menos de 15 minutos no se avisa (queda `skipped` con motivo, visible al mostrador). Se mantiene **una** lectura de Hospital por contacto y pasada (la de recordatorios se amplía; los recordatorios siguen creándose sólo para `[hoy, hoy+2]`). | Prueba nueva: el simulado cuenta lecturas por contacto (exactamente una) y registra el `to` pedido (hoy+30); recordatorios sólo para las citas de los dos primeros días (regresión de `ReminderSyncDetectsHospitalChangesAndNeverDuplicates` en verde sin tocar sus asserts). |
| AVC-13 | Administración: en la configuración de recordatorios, el administrador enciende o apaga «Avisar cancelaciones y cambios de la clínica» (`Tenant.ChangeNoticesEnabled`, apagado por defecto; auditoría `appointment_notices.configured`) y ve el estado de las dos plantillas como ve las de recordatorio (`ReminderEndpoints.cs:79-91`). Mientras una plantilla no esté `APPROVED`, sus avisos quedan pendientes con «Plantilla pendiente de aprobación» y no sale texto libre ni otra plantilla. | Backend: extensión de las pruebas de `ReminderEndpoints` (rol y auditoría) y teoría con estados de Meta. Navegador: `frontend/tests/reminders.spec.ts` con el interruptor y los estados. |
| AVC-14 | Fallo de Kapso: como `Dispatch` hoy (`AppointmentReminders.cs:203-212`): 4xx ⇒ `failed`, 5xx/timeout/sin id ⇒ `uncertain`, nada se reintenta, `Activity` para el mostrador. Hospital caído o 4xx en la relectura ⇒ el aviso sigue pendiente y se reintenta **la lectura** en la siguiente pasada (nunca el envío). | Teoría nueva con los mismos casos que RCT-10, más Hospital 500/timeout en la relectura. |
| AVC-15 | El mostrador ve los avisos: en la conversación, la burbuja de plantilla y una `Activity` «Aviso automático: la clínica canceló la cita del dd/MM a las HH:mm» / «…movió la cita a…»; en la cola de recordatorios de administración, los avisos con su estado (`pending`, `sent`, `uncertain`, `failed`, `cancelled`, `skipped`) y motivo. | `frontend/tests/reminders.spec.ts` y `ui-tests/chat-panel.test.ts`. |

## Anti-criterios

- Avisar una cancelación del paciente, o cualquier estado que no sea `cancelled-by-clinic` con
  `to-call`.
- Inferir quién movió una cita por la hora, por el `User-Agent` o por el texto del historial: lo que no
  publica Hospital no se adivina (A-6 decide la regla, no una heurística).
- Avisar un cambio sin línea base («primera vez vista» no es «cambió»).
- Marcar `notified` en Hospital por haber llamado a Kapso, sin `delivered`/`read`.
- Una segunda lectura de Hospital por contacto y pasada sólo para avisos (dobla la carga de la cuenta de
  servicio a 500 clínicas).
- Nombre del doctor, servicio, motivo de la cancelación o cualquier dato clínico en el aviso.
- Avisar desde el número general (`Mode = "reminders"`): ese modo sólo tiene el contrato mínimo del
  criterio 41 y no guarda contactos (A17).
- Reintentar un envío `uncertain` o recrear un aviso para el mismo hecho de INV-AVC-1.
- Cambiar la semántica de los recordatorios: siguen creándose para `[hoy, hoy+2]` y se cancelan igual.

## Límite conocido

- **Candado consultivo y conexión caída (ticket D5-T1).** La pasada de avisos (`AppointmentReminders.Sync` → `Observe`) corre bajo el
  candado de sesión del inquilino (`pg_advisory_lock`). Si la conexión cae con el candado tomado, Postgres lo suelta y otra pasada puede
  entrar: un aviso `pending` podría enviarse dos veces. Queda como límite (`ponytail:` en el código); el arreglo es un candado por
  transacción o un `UPDATE … WHERE status='pending'` condicional antes de enviar.

## Fuera de alcance (por nombre)

Webhook o cola de eventos de Hospital hacia Recepción · avisar por SMS o correo · avisar a quien no
autorizó · avisar inasistencias (I-6) · botones en el aviso («Elegir otra fecha») · reagendar solo ·
avisar cambios de doctor o de duración sin cambio de inicio · avisos del número general.

## Preguntas

**Bloqueantes de encender, no de construir** (trámites externos del dueño):

- **OQ-D5-1 — Meta.** Aprobación de las cinco plantillas de D5 (tres de RCT, dos de AVC) en la WABA de
  cada clínica. → Meta, vía el operador.
- **OQ-D5-3 — contratos (B1, R07).** Encargados Kapso y Meta firmados y en `docs/legal/sub-procesadores.md`
  de Hospital antes del primer envío real. → dueño.

**Asumidas — instrucción del dueño 2026-12-08** (con base OpenMRS y la práctica de bandejas WhatsApp Business;
se construye ya, detrás de `TEMPLATE_OUTREACH_ENABLED` y `ChangeNoticesEnabled`, apagadas hasta el despliegue):

- **OQ-D5-2 — consentimiento.** `ReminderConsentAt` cubre recordatorios, avisos de cancelación o cambio y
  recontactos **sobre la propia atención** (mensajes transaccionales). El marketing queda excluido. Que el
  paciente haya escrito primero sólo abre la ventana de 24 h: **no es consentimiento**.
- **OQ-D5-4 — contacto seguro.** Los avisos y las plantillas nunca llevan contenido clínico: sólo la clínica,
  la fecha y hora, y la acción (INV-AVC-4, INV-RCT-2).
- **OQ-D5-5 — aviso de asistente.** El primer mensaje del agente en cada conversación nueva lleva un aviso
  breve («Soy el asistente automático de <clínica>. Escribe PERSONA para hablar con alguien.»), también
  cuando el paciente responde a una plantilla. Criterio RCT-18 en [recontacto-con-plantilla.md](recontacto-con-plantilla.md).
- **OQ-D5-6 — urgencias dentales** y **OQ-D5-7 — menores**: en [agendar-por-servicio.md](agendar-por-servicio.md#preguntas)
  (SRV-13, SRV-14, EVD-5…EVD-9).
- **Migración** (`ChangeNoticesEnabled`, avisos con índice único, línea base de citas): **co-firmada por el
  dueño el 2026-12-08**. Su contenido exacto está en [d5-recontacto.plan.md](d5-recontacto.plan.md) §D-4.

**Asumidas** (producto; precedente Open Dental / Dentrix: el aviso de reprogramación sale siempre que
cambia la hora; se publican):

- A-6: se avisa **todo** cambio de inicio hecho fuera de Recepción, aunque el mostrador de Hospital lo
  hiciera a petición del paciente por teléfono: el aviso confirma la hora nueva y es inocuo. Hospital no
  publica el autor del movimiento; pedirlo sería un contrato nuevo sin necesidad hoy.
- A-7: una cancelación «por el hospital» hecha desde el mostrador de Recepción (`AppointmentCancellation`)
  se avisa como cualquier otra cancelación de la clínica.
- A-8: horizonte de 30 días; lo que esté más lejos lo sigue cubriendo la lista «por avisar» de Hospital.
- A-9: `notified` en Hospital sólo con `delivered`/`read` (AVC-10).
- A-10: interruptor por inquilino `ChangeNoticesEnabled` (migración de Recepción, sin PHI nueva) además de
  `REMINDERS_SEND_ENABLED`, porque OQ-D5-2 puede contestarse distinto para recordatorios y para avisos.
- A-11: los avisos salen por el canal de recordatorios (`ReminderChannelId`), no por el último canal de
  la conversación.
