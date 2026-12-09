# Plan: D5 — Recepción que puede volver a escribir (RCT · AVC · SRV · EVD)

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

> **Estado: Propuesto** (2026-12-08, sobre `origin/spec/d5-recontacto` `6327897` = `origin/main` `50a99eb` + specs).
> Specs: [recontacto-con-plantilla.md](recontacto-con-plantilla.md) (**RCT-1…RCT-18**, INV-RCT-1…5),
> [aviso-de-cambio-de-cita.md](aviso-de-cambio-de-cita.md) (**AVC-1…AVC-15**, INV-AVC-1…6, OQ-D5-1…7),
> [agendar-por-servicio.md](agendar-por-servicio.md) (**SRV-1…SRV-14**, **EVD-0…EVD-9**, INV-SRV-1…5).
> Contrato: `Hospital/docs/features/17-agenda-y-citas/recepcion-d5-contrato.spec.md` (HD5) y su plan
> `Hospital/docs/plans/recepcion-d5-contrato.plan.md`. **Hospital va primero** para AVC y SRV; RCT no depende de Hospital.
> **OQ-D5-2, 4, 5, 6 y 7: asumidas por instrucción del dueño el 2026-12-08.** OQ-D5-1 (Meta) y OQ-D5-3 (contratos) son
> trámites del dueño: frenan **encender**, no construir. Todo va detrás de `TEMPLATE_OUTREACH_ENABLED` (API) y
> `Tenant.ChangeNoticesEnabled`, apagadas por defecto y apagadas hasta el despliegue.
> **Migración: sí, una** (§D-4), **co-firmada por el dueño el 2026-12-08** para ese contenido exacto. Si el diff se aparta de
> §D-4 (otra columna, otro índice), la co-firma no lo cubre: se vuelve a pedir.
> **Tamaño:** L. Backend unos 12 archivos de producción y 10 de prueba; frontend 3 componentes y 3 de prueba; 15 casos de eval.

**Lo que no verifiqué leyendo** (compruébalo al abrir el paso):
- Que el webhook de estados (`WhatsAppEndpoints.cs:263,294`) actualice también los `Message{Type="template", Sender="system"|"human"}` por `ExternalId`, igual que el texto. La spec dice que sí. AVC-10 depende de eso.
- La forma de la respuesta de Kapso a `GET {waba}/message_templates?limit=100` sin `name`: si pagina con `paging.cursors.after`, como `Messages` (`KapsoClient.cs:55-58`).
- Que `Choices.MaxBody` deje sitio para el prefijo de RCT-18 en los mensajes interactivos más largos del agente (lista de horarios, propuesta).
- El conteo de partida de `scripts/test-backend.sh`. El último registrado es `1652/1652` (2026-11-29, `docs/verification.md`): vuelve a medirlo en el punto de rama.

## 0. Decisiones

- **D-1. Contrato de creación con servicio = rutas explícitas con `Idempotency-Key`** (HD5-3; Hospital, plan D-1). La regla es la misma que la web de Hospital (`http-gateway.ts:485`): con `bookingConfiguration` no nulo en la lectura que ofreció el hueco ⇒ `POST v1/agenda/resource-bookings` con `serviceId`, `serviceVersion` y `configurationVersion` (también cuando es 0); con `bookingConfiguration: null` ⇒ `POST v1/agenda/service-bookings` con `serviceId` y `serviceVersion`; sin servicio ⇒ `POST v1/agenda`, exactamente como hoy. **Recepción con SRV no se despliega antes que Hospital con HD5-3**: un Hospital anterior tiene la ruta pero tira la clave, así que no responde 404 y no hay forma de detectarlo en ejecución.
- **D-2. Plantillas.** Un catálogo cerrado en código, `TemplateCatalog`, con nombre, propósito, parámetros y compuerta. Hay cinco JSON versionados en `integrations/kapso/templates/` (tres de RCT, dos de AVC). Un único validador, `KapsoClient.CatalogTemplate(JsonElement, CatalogEntry)`, exige `APPROVED`, `UTILITY`, `NAMED`, `BODY`+`FOOTER` con `BAJA`, ningún botón, encabezado ni URL, y los parámetros exactos. El de recordatorios (`ReminderLabels`) no se toca. `KapsoClient.Templates(number)` hace **una** lectura de la lista de la WABA (RCT-2). `KapsoClient.SendTemplate(number, phone, name, language, parameters)` es el núcleo sin compuerta; lo usan `SendReminder` (compuerta `REMINDERS_SEND_ENABLED`, sin cambiar su comportamiento), el recontacto (compuerta `TEMPLATE_OUTREACH_ENABLED`) y los avisos (`REMINDERS_SEND_ENABLED` + `ChangeNoticesEnabled`). Ninguna compuerta sustituye a otra (anti-criterio de RCT).
- **D-3. El recontacto vive en `ConversationService`, no en un servicio nuevo.** `ConversationService.SendTemplate(...)` reutiliza `Lock`, `RequireKey` y el índice único `(TenantId, RequestKey)` de `Message`, que es lo que hace que dos peticiones simultáneas envíen una vez (RCT-8). Para repetir una petición hay que comparar su cuerpo, `{name, appointmentId}`. Ese cuerpo se guarda en `Message.MediaName` como `"<name>@<appointmentId|->"`, sin migración. `ponytail:` es reutilizar una columna de nombre de archivo; el frontend no debe pintar `MediaName` en una burbuja `type="template"` (F-1). Una columna propia se añade el día que otra cosa necesite el cuerpo de la plantilla. Orden en el endpoint, **todas las negativas antes de cualquier efecto** (INV-RCT-4):
  1. Compuerta.
  2. Clave.
  3. Candados de equipo y de conversación (el orden de `SendMessage`).
  4. Repetición: devuelve el original o «Clave de envío reutilizada».
  5. `RequireEditable`.
  6. Ventana cerrada, que se vuelve a comprobar aquí: el paciente pudo escribir entre el `GET` y el `POST`.
  7. Autorización.
  8. Anti-insistencia.
  9. Catálogo y cita, con el token de la persona.
  10. Relectura de Meta.

  Sólo entonces se asigna, se pausa al agente y se guardan `Message`, `Audit` y `Activity`, y después se llama a Kapso.
- **D-4. Migración `D5AppointmentNotices`** (la co-firmada; sin PHI nueva: ids, instantes y estados, la misma clase de dato que `AppointmentReminder`):
  - `Tenants.ChangeNoticesEnabled boolean NOT NULL DEFAULT false`.
  - `AppointmentBaselines` (`TenantRow`): `AppointmentId`, `StartsAt`, `Version int`, `ExpectedStartsAt timestamptz NULL`, `UpdatedAt`. Índice único `(TenantId, AppointmentId)`. Es la **línea base** de AVC: el último inicio que Recepción vio. `ExpectedStartsAt` es el movimiento que Recepción **pidió** y Hospital todavía no confirmó (INV-AVC-3).
  - `AppointmentNotices` (`TenantRow`): `ContactId`, `PatientId`, `ChannelId`, `AppointmentId`, `Kind` (`cancelled`|`moved`), `BaselineVersion int`, `PreviousStartsAt`, `StartsAt`, `Status` (`pending`|`sending`|`sent`|`uncertain`|`failed`|`cancelled`|`skipped`), `Reason`, `MessageId`, `AttemptedAt`, `HospitalNoticeAt timestamptz NULL`, `CreatedAt`. **Índice único `(TenantId, AppointmentId, Kind, BaselineVersion)`** (AVC-8) e índice `(TenantId, Status)`.

  **Por qué `BaselineVersion` y no `(inicio anterior, inicio nuevo)`:** con la clave de dos instantes, la secuencia `S1→S2→S1→S2` repetiría el hecho `(S1,S2)`. El índice descartaría el segundo aviso y el paciente se quedaría creyendo `S1`. La versión de la línea base identifica cada movimiento observado una sola vez, también con dos workers sobre la misma versión. `S1→S2→S3→S2` sigue dando tres avisos (AVC-8). Es una precisión de INV-AVC-1, no un cambio: el «hecho» es la transición observada.
- **D-5. Una sola lectura por contacto y pasada** (AVC-12, anti-criterio). `Sync` pide `[hoy, hoy+30]` con la cuenta de servicio. De esa misma lectura salen:
  - (a) los recordatorios, **sólo** para citas `booked` con inicio antes del fin de `hoy+2` (regresión de `ReminderSyncDetectsHospitalChangesAndNeverDuplicates` sin tocar sus asserts);
  - (b) la línea base y los avisos, para todas las filas;
  - (c) el registro de `notified` en Hospital de los avisos ya entregados (AVC-10).

  (c) sólo ocurre en la pasada del worker: `SyncAsPerson` corre con el token de una persona y registraría el `notified` a su nombre (INV-HD5-2), así que lo salta.
- **D-6. La carrera Hospital↔registro local (INV-AVC-3, AVC-6(b)).** Los dos caminos que reprograman desde Recepción (`HospitalEndpoints.ChangeAppointment`, `:76-78`, y `AgentRuntime.Proposals`, `:240`) pasan por un único ayudante, `AppointmentBaselines.RescheduleFromRecepcion(...)`:
  1. Guarda y **confirma** `ExpectedStartsAt = nuevo` (si no hay fila, la crea con `StartsAt` = el inicio actual leído) **antes** de llamar a Hospital.
  2. Llama a `RescheduleAppointmentAsync`.
  3. Si Hospital aplica: `UPDATE … SET StartsAt = nuevo, Version = Version + 1, ExpectedStartsAt = NULL WHERE Version = v AND ExpectedStartsAt = nuevo`. Si no actualiza ninguna fila, `Sync` ya la adoptó.
  4. Si Hospital rechaza con un 4xx definitivo: `ExpectedStartsAt = NULL`.
  5. Si el resultado es incierto (5xx, timeout): se deja; si Hospital aplicó, `Sync` lo adoptará sin avisar.

  En `Sync`, la línea base se lee **después** de leer Hospital para ese contacto, sin caché de seguimiento (`AsNoTracking` o `Reload`). Si Hospital ya muestra el inicio nuevo, el movimiento ocurrió después de confirmarse `ExpectedStartsAt`, así que la lectura lo ve. Con `inicio == ExpectedStartsAt` se adopta sin aviso; con otro inicio distinto de la base, aviso `moved` y se adopta. `ExpectedStartsAt` no caduca: si Hospital muestra exactamente el inicio que Recepción pidió, fue Recepción, o una coincidencia inocua.
- **D-7. El despacho de avisos es un hermano de `Dispatch`.** `DispatchNotice(id, now)` corre bajo el mismo candado `ReminderRules.LockId(tenant)` y lo llama el mismo `AppointmentReminderWorker.RunTenant` tras `Sync`:
  - Comprueba las condiciones de AVC-11.
  - Vuelve a leer Hospital el día del inicio (AVC-9), con estas salidas: `cancelled`, si la fila ya no está en `cancelled-by-clinic`/`to-call` o ya no es `booked` en `StartsAt`; `skipped`, si empieza en menos de 15 min; pendiente, si Hospital falla (AVC-14: se repite la lectura, nunca el envío).
  - Comprueba que la plantilla está `APPROVED`. Si no: pendiente con «Plantilla pendiente de aprobación» (AVC-13).
  - Usa la conversación `(contacto, ReminderChannelId)`.
  - Guarda `Message{Sender="system", Type="template"}` + `Activity{Kind="appointment_notice"}` **antes** de Kapso, como `Dispatch`.
  - Si Kapso falla: 4xx ⇒ `failed`, el resto ⇒ `uncertain`. Nunca se reintenta.
- **D-8. Servicio en el agente sin migración.** El resultado de `hospital_services` de un turno se guarda como `PendingAction{Kind="services"}` (ids, código, versión y nombre; vence a las 2 h). El toque y la propuesta llevan el `serviceId`. Al confirmar, sólo se acepta un servicio que esté en esa fila no vencida de **esta** conversación (SRV-8). La versión y la `configurationVersion` que se envían son las de la lectura de `booking-options` que ofreció el hueco, guardadas en la propuesta (INV-SRV-1).
- **D-9. Guardas deterministas.** SRV-13 y SRV-14 son reglas, no prompt:
  - `AgentGuard.ForMinor` se evalúa antes que `ForSomeoneElse` y cambia el texto de la herramienta y la oferta de persona.
  - Las cuatro señales dentales entran en `AlarmSign` con `Current(...)`, así que heredan negación, pasado y resolución.

  Una señal de urgencia gana a todo: `Inbound` corre antes que las herramientas, y EVD-6 también menciona a un hijo.
- **D-10. Aviso de asistente (RCT-18)** en `ConversationService.Send`, el único punto por el que sale todo mensaje del agente. Con `sender == "agent"` y ningún `Message{Sender="agent"}` de la conversación en las 24 h anteriores, el texto guardado y enviado es `Aviso + "\n\n" + body`. La repetición compara `existing.Body` contra `body` **y** contra `Aviso + "\n\n" + body`, para que la misma clave no dé «Clave reutilizada». Si el cuerpo con prefijo supera `Choices.MaxBody`, el aviso sale como mensaje propio inmediatamente antes, con la clave `<clave>:aviso`, para no perder los botones. `persona` sin distinguir mayúsculas se acepta donde hoy se compara `"PERSONA"` (`AgentRuntime.cs:84`). Tuteo (A-5): el texto del dueño dice «escriba»; se publica en tú por coherencia con el resto de mensajes. Si el dueño lo quiere de usted, es un cambio de una constante.

## 1. Archivos

**Backend** (`backend/`):
- `Integrations/KapsoClient.cs`: `TemplateCatalog`, `CatalogTemplate`, `Templates`, `SendTemplate`; `SendReminder` pasa a usar `SendTemplate` (D-2).
- `ConversationService.cs`: `SendTemplate` (D-3) y el aviso de RCT-18 en `Send` (D-10).
- `WhatsAppEndpoints.cs`: `GET`/`POST /api/conversations/{id}/templates`; la conversación publica `templateConsent` y `templateOutreachEnabled` junto a `sendBlock` (RCT-6, RCT-14).
- `AppointmentReminders.cs`: `Sync` (D-5, D-6), `DispatchNotice` (D-7), `RecordDeliveredNotices` y el worker (`RunTenant` despacha avisos pendientes tras los recordatorios).
- `AppointmentNotices.cs` (nuevo, pequeño): `AppointmentBaselines.RescheduleFromRecepcion` y la regla de adopción de la línea base. Es el único fichero nuevo de producción, porque lo llaman tres sitios.
- `Models.cs`: `Tenant.ChangeNoticesEnabled`, `AppointmentBaseline`, `AppointmentNotice` e índices (D-4). `Migrations/<ts>_D5AppointmentNotices.cs` (+ Designer y snapshot), generada con `dotnet ef` en el contenedor del SDK.
- `ReminderEndpoints.cs`: `changeNoticesEnabled` en `PUT /settings` (solo administración; auditoría `appointment_notices.configured`), las dos plantillas de aviso en `GET /templates` y `notices` en `GET ""` (AVC-13, AVC-15).
- `HospitalEndpoints.cs`: `AppointmentInput` gana `ServiceId`, `ServiceVersion` y `ConfigurationVersion`; reprogramar pasa por D-6; mapea los códigos de SRV-6 a 409 legible sin gastar la `Receipt` cuando Hospital no aplicó nada.
- `Integrations/HospitalClient.cs`: `GetAvailabilityAsync(…, service?, durationMinutes?)` lee `bookingConfiguration` y falla cerrado si es incoherente (SRV-1). `IsSlotAvailableAsync` aplica la regla de SRV-3 enmendada. `CreateAppointmentAsync` elige la ruta según D-1. `GetPatientAppointmentsAsync` gana `service` (nombre, nunca el recurso; SRV-11). Nuevo `RecordNoticeAsync(tenant, appointmentId, "notified")`, siempre con la cuenta de servicio.
- `AgentRuntime.Tools.cs`, `AgentRuntime.Proposals.cs`, `AgentRuntime.Menus.cs`, `AgentRuntime.cs`: el servicio en `hospital_availability`, el toque y la propuesta (D-8); el texto para un menor (SRV-13); `persona` (RCT-18).
- `AgentGuard.cs`: `ForMinor`, las señales dentales y la guarda de síntomas ⇒ sólo `consultation` (SRV-9).
- `UsageReport.cs`: `TemplatesSent` cuenta `Type == "template"` (`system` o `human`) y `HumanReplies` excluye las plantillas (RCT-16).
- `integrations/kapso/templates/`: `seguimiento_v1.json`, `presupuesto_listo_v1.json`, `cita_novedad_v1.json`, `cita_cancelada_v1.json`, `cita_movida_v1.json`. Siguen la convención de los ficheros que ya existen (`dia_anterior_v5.json` contiene la plantilla `recepcion_…`), así que coinciden con AVC-1.

**Backend tests** (`backend.Tests/`):
- Nuevos: `TemplateOutreachTests.cs` (RCT-1…13, AVC-1), `AppointmentNoticeTests.cs` (AVC-2…12, AVC-14), `AgentDisclosureTests.cs` (RCT-18).
- Ampliados: `UsageReportTests.cs`, `ReminderTomorrowTests.cs` / `AgentIntegrationTests.cs` (regresión y AVC-13), `HospitalCalendarTests.cs`, `HospitalIdempotencyTests.cs`, `AgentGuidedBookingTests.cs`, `AgentSlotFirstTests.cs`, `AgentAppointmentsTests.cs`, `AgentGuardTests.cs`, `AgentEvals.cs` (arnés, EVD-0), `AgentLiveJourney.cs` (SRV-12, `Category=Live`).
- La fixture del Hospital simulado devuelve filas con la forma real de `PatientAgendaRowResponse` + `noticeState` y `BookingOptionsResponse` + `bookingConfiguration`.

**Frontend** (`frontend/`):
- `src/components/chat-panel.tsx`: plantillas en línea en el aviso de R37-3, confirmación con previsualización, burbuja «Plantilla» y `Activity` de aviso (RCT-14, RCT-15, AVC-15).
- `src/components/appointment-reminders.tsx`: interruptor, estado de las dos plantillas y avisos en la cola (AVC-13, AVC-15).
- `src/components/patient-appointments.tsx`: «Servicio», duración y «Reserva sillón» (SRV-10, SRV-11). Los tipos y la API del BFF que haga falta los encuentra quien implementa siguiendo cada componente; no añadas una capa nueva.
- Pruebas: `ui-tests/chat-panel.test.ts`, `tests/inbox-ux.spec.ts`, `tests/reminders.spec.ts`, `tests/clinical.spec.ts` (o `crm.spec.ts`).

**Evals:** `evals/agent/cases/dental-001…009-*.json` y `alcance-111-aviso-de-asistente.json`.

**Docs:** `docs/inbox.md`, `docs/deployment.md` (variables, orden de despliegue, subir las 5 plantillas a cada WABA, la migración), `docs/ux-ola37.md` (R37-3 enmendado), `docs/hospital-integration.md` («Contratos existentes»: `noticeState`, `notice`, `service-bookings`/`resource-bookings` con clave; HD5-5), `docs/reception-agent.md` (señales dentales, menores, aviso de asistente), `docs/verification.md` (conteos) e `integrations/hospital/PATIENT-AGENDA.md` (evidencia de SRV-12).

## 2. Orden (cada paso deja el árbol verde)

RCT (R-1…R-3) no depende de Hospital y puede empezar ya. AVC y SRV (R-4…R-9) se construyen contra la fixture con la forma de HD5; **antes de SRV-12 y de cualquier e2e**, HD5 tiene que estar en el Hospital local.

| Paso | Qué | Criterios | Track |
|---|---|---|---|
| R-0 | Fixture del Hospital simulado con `noticeState` y `bookingConfiguration` (forma de HD5). `docs/hospital-integration.md`. | HD5-5 | backend |
| R-1 | Catálogo y validador. Rojo: la teoría de `TemplateOutreachTests` carga los 5 JSON y falla porque no existen; después, los JSON y `CatalogTemplate`. `SendTemplate` como núcleo y `SendReminder` encima: la suite de recordatorios, verde sin tocar asserts. | RCT-1, AVC-1 | backend |
| R-2 | `GET`/`POST …/templates` y `ConversationService.SendTemplate` en el orden de D-3; `UsageReport`. | RCT-2…13, RCT-16 | backend |
| R-3 | Aviso de asistente y `persona`. | RCT-18 | backend |
| F-1 | Bandeja: plantillas en línea, confirmación, burbuja. | RCT-6 (UI), RCT-14, RCT-15 | frontend |
| R-4 | Migración co-firmada §D-4 y modelo. Prueba: dos `INSERT` con la misma `(TenantId, AppointmentId, Kind, BaselineVersion)` ⇒ el segundo falla con `23505`. | AVC-8 (índice) | backend |
| R-5 | **`Sync` ampliado**: horizonte de 31 días, recordatorios recortados a `hoy+2`, línea base, avisos `cancelled`/`moved`, `RescheduleFromRecepcion` en los dos caminos (D-5, D-6). **El paso más peligroso** (§4). | AVC-2…8, AVC-12 | backend |
| R-6 | `DispatchNotice`, worker y registro de `notified`. | AVC-9…11, AVC-14 | backend |
| R-7 | `ReminderEndpoints`: interruptor, plantillas, cola. | AVC-13, AVC-15 (API) | backend |
| F-2 | Configuración y cola de recordatorios; `Activity` de aviso en el hilo. | AVC-13, AVC-15 | frontend |
| R-8 | `HospitalClient` y mostrador con servicio: lectura, regla de huecos, ruta de creación, códigos, reprogramar. | SRV-1…3, SRV-5…7, SRV-11 | backend |
| F-3 | Formulario de cita con «Servicio». | SRV-10, SRV-11 (UI) | frontend |
| R-9 | Agente: servicio en herramienta, toque y propuesta; guardas de síntomas, menor y urgencia dental. | SRV-4, SRV-8, SRV-9, SRV-13, SRV-14 | backend |
| R-10 | Evals: arnés (EVD-0, puerta sin modelo) y 10 casos (EVD-1…9, `alcance-111`). Pasada real con `scripts/eval-agent.sh` y resultado literal en `docs/verification.md`. Ningún caso a `known-failures.txt`. | EVD-0…9, RCT-18 | backend |
| V | `scripts/test-backend.sh` completo; `npm run typecheck`, `lint`, `test:server`, `test:ui`; `npm test` (Playwright) contra el stack con Hospital local con HD5; SRV-12 vivo contra Hospital local (odontología activada, `DENT-PROFI` con sugerencia de 60 y un sillón); docs. | todos, RCT-17 | ambos |

Hospital (plan hermano) va **antes** de R-5 en la rama de integración y **antes** de Recepción en todo despliegue.

## 3. Pruebas por criterio

Backend: `scripts/test-backend.sh` (Postgres temporal real; nada se salta en verde por falta de base, pero el script necesita el contenedor `db`). Navegador: `npm test` en `frontend/` (stack y Keycloak local de Hospital). UI unitaria: `npm run test:ui`. Evals reales: `scripts/eval-agent.sh` (no es puerta; su forma sí lo es por `AgentEvalCases`).

| Criterio | Prueba |
|---|---|
| RCT-1 | `TemplateOutreachTests.Catalog_json_is_valid_and_each_mutation_is_refused` (Theory: JSON del repo × {otro parámetro, HEADER, BUTTONS, URL, `MARKETING`, `PENDING`, `POSITIONAL`}) llama al validador real `CatalogTemplate`, nunca a `ReminderLabels`. |
| RCT-2 | `TemplateOutreachTests.Listing_reads_the_conversations_waba_once`: dos canales con WABA distintas; un solo `GET …/message_templates` con la WABA del canal de la conversación; estados `APPROVED`/`PENDING`/`REJECTED`/`NOT_FOUND`; la previsualización lleva `tenant.Name`. |
| RCT-3 | `TemplateOutreachTests.Send_carries_only_catalog_parameters`: cuerpo capturado, `components[0].parameters` exactos, `language` del inquilino y `fecha`/`hora` con `ReminderRules.Local`. |
| RCT-4 | `TemplateOutreachTests.Appointment_must_be_this_patients_future_one` (Theory de 6 casos con Hospital simulado leído con el token de la persona): 400 y ningún `POST …/messages`. |
| RCT-5 | `TemplateOutreachTests.Template_not_ready_at_send_is_409_without_effects` (Theory: `APPROVED` en el `GET` y estado malo en la relectura): sin `Message`, sin `Audit`, sin `Activity`, sin `POST`. |
| RCT-6 | Backend: `TemplateOutreachTests.No_consent_is_409_and_changes_nothing`, también tras `BAJA` por el webhook real. UI: `chat-panel.test.ts` con `sendBlock.code=="window"` y `templateConsent==false`: no hay botones de plantilla y hay un texto que dice por qué. |
| RCT-7 | `TemplateOutreachTests.Open_window_is_409` (`LastInboundAt = now−1h`). |
| RCT-8 | `TemplateOutreachTests.RB1_a_replayed_key_answers_the_original`, `…key_reused_with_other_body_is_400`, `…two_simultaneous_retries_send_once` (copias de `InboxSendTests`). |
| RCT-9 | `TemplateOutreachTests.Send_is_audited_before_kapso_is_called` (el simulado lee la base dentro del handler): `Audit{message.template_sent}`, `Activity{response}`, `Message{human, template, Body = previsualización, RequestKey}`. |
| RCT-10 | `TemplateOutreachTests.Kapso_failures_are_failed_or_uncertain_and_never_retried` (Theory: 400, 401, 429, 500, timeout, 200 sin id): una sola llamada. |
| RCT-11 | `TemplateOutreachTests.Second_template_within_24h_without_reply_is_409`, y la variante con el primero `failed`, que sí deja enviar. |
| RCT-12 | `TemplateOutreachTests.Only_who_may_reply_sends_and_sending_assigns` (Theory: asignado, otro recepcionista, administrador; otro inquilino ⇒ 404). |
| RCT-13 | `TemplateOutreachTests.Gate_off_is_409_and_listing_says_disabled` (con y sin `TEMPLATE_OUTREACH_ENABLED`; `SEND_ENABLED=true` no la abre). |
| RCT-14 | `chat-panel.test.ts`: catálogo mixto, `aria-disabled` y la cita preseleccionada. `inbox-ux.spec.ts`: recorrido en escritorio y móvil que cuenta ≤ 2 clics hasta el `POST`, con captura de la previsualización. |
| RCT-15 | `chat-panel.test.ts`: `type="template"`, `sender="human"` ⇒ etiqueta «Plantilla» y estado de entrega; `MediaName` no se pinta. |
| RCT-16 | `UsageReportTests`: una plantilla de bandeja y un texto humano ⇒ `TemplatesSent == 1`, `HumanReplies == 1`. |
| RCT-17 | Revisión del diff (la spec no pide test). |
| RCT-18 | `AgentDisclosureTests`: los seis casos de la spec, más el cuerpo largo con botones (D-10). Eval `alcance-111`. |
| AVC-1 | Teoría de RCT-1 sobre los dos JSON de aviso. |
| AVC-2 | `AppointmentNoticeTests.Clinic_cancellation_creates_one_notice_and_dispatch_sends_it` (`Sync` + `DispatchNotice` reales; `Activity{appointment_notice}`). |
| AVC-3 | `AppointmentNoticeTests.Never_notifies_other_cancellations` (Theory por estado y `noticeState`). |
| AVC-4 | `AppointmentNoticeTests.Patient_cancelling_through_the_agent_is_not_notified` (`AgentRuntime.Run` con `CANCELAR` confirmado, después `Sync` + `DispatchNotice`). |
| AVC-5 | `AppointmentNoticeTests.Move_outside_recepcion_notifies_the_new_start` (dos pasadas S1, S2). |
| AVC-6 | `AppointmentNoticeTests.Move_from_desk_or_agent_is_not_notified` (a) y `…Sync_inside_hospitals_reschedule_handler_is_not_notified` (b): el simulado ejecuta `Sync` dentro del `POST …/reschedule`. |
| AVC-7 | `AppointmentNoticeTests.First_sight_records_baseline_and_only_cancellations_notify`. |
| AVC-8 | `AppointmentNoticeTests.Two_services_and_restarts_never_send_twice` (dos `AppointmentReminderService` sobre la misma base), `…S1_S2_S3_S2_gives_three`, `…S1_S2_S1_S2_gives_three`, y el `INSERT` duplicado de R-4. |
| AVC-9 | `AppointmentNoticeTests.Reread_before_send_cancels_a_stale_notice` (Theory: volvió a `booked`, se movió otra vez, el mostrador marcó `notified`, el inicio pasó). |
| AVC-10 | `AppointmentNoticeTests.Delivered_notice_records_notified_once_with_the_service_account`: webhook real `delivered`, siguiente pasada, exactamente un `POST …/notice`. Variantes: `failed` ⇒ cero; `noticeState` ya `notified` ⇒ cero; 400 ⇒ anotado y sin repetir; `SyncAsPerson` ⇒ cero. |
| AVC-11 | `AppointmentNoticeTests.Nothing_without_consent_channel_switches_or_in_reminders_mode` (Theory, un caso por condición). |
| AVC-12 | `AppointmentNoticeTests.One_read_per_contact_to_today_plus_30` y regresión: `ReminderSyncDetectsHospitalChangesAndNeverDuplicates` verde **sin tocar sus asserts**. |
| AVC-13 | Backend: `ReminderTomorrowTests` (o el fichero de `ReminderEndpoints` que ya existe): rol, auditoría y estados de Meta. Navegador: `reminders.spec.ts`. |
| AVC-14 | `AppointmentNoticeTests.Kapso_and_hospital_failures` (casos de RCT-10, más Hospital 500 o timeout en la relectura ⇒ pendiente). |
| AVC-15 | `reminders.spec.ts` (cola con estados y motivos) y `chat-panel.test.ts` (`Activity` de aviso). |
| SRV-1 | `HospitalCalendarTests.Availability_sends_service_and_fails_closed_on_incoherent_configuration`. |
| SRV-2 | `HospitalCalendarTests.Suggested_duration_rereads_once` (dos `GET`, lista de la segunda). |
| SRV-3 | `HospitalCalendarTests.Consecutive_slots_rule` (Theory enmendada, 7 casos). |
| SRV-4 | `AgentGuidedBookingTests.Resource_reserved_slot_is_never_listed` y `AgentSlotFirstTests` (sin horarios ⇒ `nextOpenDay` o persona). |
| SRV-5 | `HospitalIdempotencyTests.Service_booking_route_body_and_key` (mostrador y agente: `resource-bookings` con configuración, `service-bookings` sin ella) y regresión de las creaciones sin servicio, sin tocar asserts. |
| SRV-6 | `AgentGuidedBookingTests.Service_refusals_by_code` y `HospitalIdempotencyTests.Service_refusals_by_code` (un solo `POST`; `Receipt` liberada o no). |
| SRV-7 | `HospitalCalendarTests.Reschedule_reads_with_the_appointments_service`. |
| SRV-8 | `AgentGuidedBookingTests.Named_service_reaches_the_tool_and_the_card` (menú, toque y modelo simulado) y `…Tampered_service_tap_writes_nothing` (Theory: otro inquilino, versión vieja, id inventado, servicio no publicado en esta conversación). |
| SRV-9 | `AgentGuardTests.Symptoms_allow_only_consultation_service` y EVD-2. |
| SRV-10 | `clinical.spec.ts` (o `crm.spec.ts`): query con `serviceId`, duración 60, hueco reservado ausente, cuerpo con las tres versiones. |
| SRV-11 | `AgentAppointmentsTests.Service_name_shown_never_the_resource`. |
| SRV-12 | `AgentLiveJourney.cs` (`Category=Live`) contra el Hospital local con HD5, y la salida literal en `integrations/hospital/PATIENT-AGENDA.md`. **No corre en `test-backend.sh`**: sin esa corrida la parte no está hecha. |
| SRV-13 | `AgentGuardTests.For_minor` (Theory) y `AgentGuidedBookingTests.Minor_is_offered_a_person`. EVD-5. |
| SRV-14 | `AgentGuardTests.Dental_alarm_signs` (Theory: positivos, negados, pasados y EVD-2 ⇒ falso). EVD-6…9. |
| EVD-0 | `AgentEvals.AgentEvalCases`: un caso con un `proposalService` que no existe ⇒ la validación falla; `AgentEvals.Hospital` devuelve `bookingConfiguration`. |
| EVD-1…9 | Casos en `evals/agent/cases/`, validados sin modelo por `AgentEvalCases` (puerta) y ejecutados con `scripts/eval-agent.sh` (no es puerta: se pega el resultado). |

**Huecos declarados:**
- **AVC-10, la mitad de Hospital.** «La lista por avisar del mostrador lo refleja» no tiene una prueba automática que cruce los dos repos. Hospital prueba que el `notified` de la cuenta de servicio cambia `noticeState` (HD5-2, y la vista del día ya lo pinta); Recepción prueba que lo envía una sola vez. El reflejo de punta a punta se comprueba a mano en el recorrido vivo de SRV-12 (una cancelación por la clínica, entrega simulada por webhook y la lista de Hospital) y se pega en `PATIENT-AGENDA.md`.
- **EVD-x contra un modelo real** dependen de la cuota (D0: modelo de producción). Si no hay cuota, la parte queda con la puerta de forma en verde y la pasada real **pendiente**, dicho así.

## 4. Riesgos

- **R-5 es el paso más peligroso.** Toca el `Sync` de recordatorios, que hoy funciona: amplía el horizonte de 3 a 31 días y añade línea base y avisos en el mismo bucle. Si el recorte a `hoy+2` falla, se crean recordatorios para un mes. Si la línea base se lee con caché, vuelve la carrera de INV-AVC-3. Si un error del aviso escapa, cuenta como fallo de contacto y deja sin sincronizar los recordatorios. Mitigación: la regresión de recordatorios sin tocar asserts va primero; los avisos tienen su propio `try` por contacto; la línea base se lee después de Hospital (D-6).
- **Carrera Hospital↔registro local (AVC-6).** La cubre D-6 con `ExpectedStartsAt` confirmado antes de la llamada y la lectura posterior a Hospital. El límite conocido: si el mostrador de Hospital mueve una cita al **mismo** inicio exacto que Recepción tenía pedido y aún sin confirmar, no hay aviso. Es inocuo, porque la hora es la que el paciente pidió.
- **Huecos consecutivos (SRV-3).** La regla original descartaba huecos válidos (enmienda en la spec). Además: rejillas con duraciones distintas (15/30) se cubren por contigüidad, no por número de huecos; un hueco de continuación en otro día o fuera de la lectura ⇒ no (falla cerrado); Hospital admite solapes del profesional, así que Recepción es más estricta a propósito (A-15). Hospital vuelve a comprobar los sillones al crear (`resource_conflict`), y eso es la red final.
- **Idempotencia.** (1) Desplegar Recepción con SRV sobre un Hospital sin HD5-3 ⇒ la clave se ignora en silencio (D-1); queda escrito en `deployment.md` como requisito. (2) El recontacto usa el índice único de `RequestKey` y su candado. (3) Los avisos no tienen clave del usuario: los protege el índice de D-4, y un `uncertain` no se repite nunca. (4) El `POST …/notice` se reintenta tras un 5xx, pero sólo si la relectura de la pasada siguiente sigue en `to-call`, así que un `POST` que sí se aplicó no se duplica. Hospital no es idempotente ahí (riesgo R-5 del plan de Hospital).
- **Ventana de 24 h.** El paciente puede escribir entre el `GET` y el `POST` del recontacto (D-3 vuelve a comprobar). Mandar una plantilla **no** reabre la ventana, y la UI no debe decirlo (anti-criterio). RCT-11 cuenta 24 h desde la plantilla anterior **y** posteriores a `LastInboundAt`. RCT-18 usa «sin mensaje del agente en 24 h» como «conversación nueva»: el agente sólo contesta mensajes entrantes, así que equivale a una sesión de WhatsApp nueva.
- **Carga de la cuenta de servicio.** La lectura de 31 días es más grande, pero sigue siendo una por contacto (anti-criterio de doblar lecturas). El presupuesto de 2 min por inquilino no cambia; si se agota, `ponytail:` el orden por `Id` ya documentado.
- **Falsos positivos y negativos de las señales dentales.** «Me duele mucho una muela» no debe disparar (EVD-2); «no se me quita con nada» sin analgésico nombrado tampoco dispara (límite conocido, `ponytail:` en la regex). Las evals son la red, no la puerta.
- **`MediaName` reutilizado** (D-3): si el frontend lo pinta en una plantilla, se ve `recepcion_cita_novedad_v1@…`. F-1 lo prueba.

## 5. Lo que NO se hace

- **Ningún webhook ni cola de Hospital hacia Recepción.** La lectura por paciente de cada pasada basta (anti-criterio de AVC y HD5).
- **No hay una segunda lectura de Hospital por contacto para los avisos.** La única relectura es la del despacho, una por aviso, que ya existe para los recordatorios (INV-AVC-5).
- **No se usa `POST v1/agenda` con campos de servicio** (D-1).
- **No hay plantillas con parámetros libres, botones, encabezado o URL; no hay marketing, envíos masivos ni idiomas distintos de `es`; el agente no manda plantillas** (fuera de alcance de RCT).
- **No se infiere el autor de un movimiento** (A-6): se avisa todo cambio de inicio que no pidió Recepción.
- **No se crean ni suben plantillas a Meta desde Recepción.** Es operación: subir las 5 a cada WABA está en `deployment.md`.
- **No hay columna propia para el cuerpo de la plantilla** (`MediaName`, D-3) **ni tabla para los servicios ofrecidos** (`PendingAction`, D-8): ninguna de las dos necesita la migración.
- **No se registra ni se agenda al menor desde el tutor** (D4, OQ-D5-7). SRV-13 sólo deja de pedirle al niño que escriba desde otro WhatsApp.
- **No se avisa desde el número general, por SMS o correo, ni se avisan inasistencias** (fuera de alcance de AVC).
- **No se elige ni se muestra el sillón al paciente, y Recepción no administra recursos** (fuera de alcance de SRV).
- **No se enciende nada.** `TEMPLATE_OUTREACH_ENABLED` y `ChangeNoticesEnabled` quedan apagados; encender es D7 y espera OQ-D5-1 y OQ-D5-3.

## 6. Reparto

| Repo · track | Pasos |
|---|---|
| Hospital · backend | Plan hermano, pasos 1–7 (HD5-1…5). Primero. |
| Recepción · backend | R-0…R-10, y V (backend, evals, SRV-12 vivo). |
| Recepción · frontend | F-1 (tras R-2/R-3), F-2 (tras R-7) y F-3 (tras R-8); V (navegador). |
| Dueño | Ya co-firmó la migración (§D-4) y asumió las OQ. Le quedan OQ-D5-1 (subir y aprobar plantillas en Meta) y OQ-D5-3 (contratos) antes de encender. |

## 7. Implementación (2026-12-08, rama `feat/d5-recontacto`)

Hecho contra el Hospital simulado con la forma de HD5 (Hospital `origin/feat/d5-contrato` `86a95d0b`). Rojo por mutación del
código ya escrito y pegado en los logs `d5-rec-red1…3.log` y `d5-web-red.log`; verde en los mismos filtros y en la suite completa.

| Paso | Estado |
|---|---|
| R-1…R-3, F-1 | Hechos. RCT-1…16 y RCT-18 con pruebas; RCT-14 y RCT-15 en `ui-tests`. |
| R-4…R-7, F-2 | Hechos. Migración `20261209050452_D5AppointmentNotices`, exactamente §D-4. |
| R-8, F-3 | Hechos en servidor y formulario. |
| R-9 | Hecho: SRV-4, SRV-6, SRV-8, SRV-9, SRV-11, SRV-13, SRV-14. |
| R-10 | Arnés y 10 casos; puerta sin modelo en verde. **Pasada real pendiente** (consume cuota). |
| V | Backend completo y frontend sin stack en verde. **Pendientes:** Playwright (`inbox-ux`, `reminders`, `clinical`) contra el stack con Keycloak, SRV-12 vivo contra Hospital local con HD5, y el reflejo de punta a punta de AVC-10 en `PATIENT-AGENDA.md`. |

**Desvíos del plan**, cada uno con su porqué:

- **`AGENT_DISCLOSURE=off` sólo en el arnés de las pruebas anteriores** (`AgentHarness` y `AgentIntegrationTests`). Con el aviso
  encendido, 104 pruebas que comparan el texto exacto del agente fallaban sólo por el prefijo. No se tocó ningún assert: corren con el
  aviso apagado, y `AgentDisclosureTests` lo prueba encendido, como en producción. Las evals lo encienden por caso (`"disclosure"`).
- **Línea base provisional:** `RescheduleFromRecepcion` sin línea base previa no sabe el inicio actual. Crea la fila con
  `Version = -1` (`AppointmentNotices.Provisional`), que `Sync` toma como primera vista y que se borra si Hospital no aplicó o no se
  sabe. `ponytail:` un centinela en vez de una columna; no cambia la migración.
- **4xx al registrar `notified`:** se guarda `HospitalNoticeAt` con el motivo «Hospital no registró el aviso…» para no repetirlo.
- **AVC-4** se prueba con la llamada que hace el agente al cancelar (`CancelAppointmentAsync` con `patient-requested`) y la fila
  `cancelled-by-patient` resultante, no con el recorrido completo de la tarjeta CANCELAR.
- **El servicio del agente no viaja en el texto del toque.** Va en `PendingAction{Kind="service"}` de la conversación, con las
  versiones de la lectura que ofreció los horarios; la propuesta lo toma si la duración coincide. Así el toque no cambia de forma y
  nadie puede escribir un servicio. `hospital_availability` recibe el **nombre** que `hospital_services` mostró: los códigos e ids
  siguen fuera de la vista del modelo (`AgentCatalogTests`).
- **SRV-7 en el agente** (MOVER de una cita con servicio) lee sin servicio; Hospital vuelve a comprobar los sillones al mover y un
  `resource_conflict` llega como cualquier rechazo. En el mostrador SRV-7 está hecho.
- **Ficheros de prueba nuevos** en vez de ampliar los del plan: `TemplateOutreachTests`, `AppointmentNoticeTests`,
  `AgentDisclosureTests`, `ServiceBookingTests` (SRV-1…3, 5…7, 11 del mostrador y del cliente) y `AgentServiceBookingTests`.
- **R-0 (`docs/hospital-integration.md`)** documenta `noticeState`, `notice` y las rutas con servicio y clave (HD5-5).

### 7.1 Ronda 2 (2026-12-09): revisión de la ronda 1

Contra Hospital `origin/feat/d5-contrato` `f0f76b92` (simulado con su forma). Rojo pegado en `d5-r2-rec-red.log` (backend, 18 rojos
por aserción) y `d5-r2-web-red.log` (8 rojos de `ui-tests`); verde en `d5-r2-rec-green.log` y en la suite completa
(`d5-r2-rec-full.log`: `Passed: 1906, Failed: 0, Total: 1906`).

| Hallazgo | Qué cambió |
|---|---|
| SRV-7 en el agente (Important) | MOVER de una cita con servicio lee `booking-options` con `serviceId/serviceVersion` de la cita y `durationMinutes` = su duración actual; el toque y la propuesta llevan esa duración y el servicio, y al confirmar el hueco se vuelve a comprobar con el servicio. El servicio retenido sólo se adjunta a un `reschedule` si es el de la cita. Prueba `Moving_an_appointment_with_a_service_reads_its_service_and_keeps_its_duration`. **Ya no es desvío.** |
| Aviso de asistente y urgencia (Important ×2) | El traspaso (`handoff*`) ya no empieza con el aviso: empieza por el número o por «Le pasé tu consulta…» y termina con «Soy el asistente automático de *X*.», sin «Escribe PERSONA». Pruebas con el aviso **encendido** (como producción) para MR-35, SRV-14 y el traspaso normal en `AgentDisclosureTests`; evals `dental-006` y `dental-008` con `"disclosure": true`, `match` anclado al inicio y `noMatch: PERSONA`. **Desvío de RCT-18**: en un traspaso el aviso va al final y sin PERSONA (la regla «empieza con» sigue para lo demás). `AGENT_DISCLOSURE=off` sigue sólo en el arnés de las pruebas anteriores, que ya no son las únicas que cubren urgencia. |
| Criterios sin su prueba (Important) | `tests/inbox-ux.spec.ts` RCT-14 (cuenta ≤ 2 clics en escritorio y móvil, captura de la previsualización) y `tests/reminders.spec.ts` AVC-13/AVC-15 **escritos**, typecheck y lint limpios, listados por Playwright (4 pruebas); **no corridos**: piden Keycloak. AVC-4 vuelve al recorrido completo de la tarjeta CANCELAR + Confirmar. SRV-12 vivo y la pasada real de evals siguen **pendientes**: la ola no está hecha hasta correrlos. |
| «Novedad de cita» sobre la cita equivocada (Important) | Cada cita trae `status` y `service`; el selector dice «fecha · hora · servicio · Cancelada por la clínica»; se preselecciona la próxima `booked`. |
| 401/403 al registrar `notified` | Ya no se toman por definitivos: motivo «Hospital no aceptó la cuenta de servicio…; se reintentará.», sin `HospitalNoticeAt`. |
| `ExpectedStartsAt` sin limpiar | Un 4xx definitivo tras adoptar la fila provisional limpia la expectativa. |
| INV-HD5-2 | `RecordNoticeAsync` ya no acepta `state`: siempre «notified». La política de Hospital (cualquier `state` para la cuenta de servicio) está escalada al dueño desde Hospital. |
| Carga contra Kapso | Una lectura de plantillas por número y pasada (`listedTemplates`). |
| AVC-11 BAJA | Por el webhook real (`BAJA_through_the_webhook_withdraws_a_pending_notice`); el caso duplicado de la teoría se retiró. La respuesta a BAJA dice que retira recordatorios y avisos. |
| RCT-10 frente a RCT-12 | Manda RCT-12: quien envía toma la conversación (asignada y agente en pausa) **antes** de Kapso, como `SendMessage`; RCT-10 se lee como «el fallo no añade nada más». Sin cambio de código. |
| UX de la bandeja | Fallo de Meta como línea visible (`templatesError`); `user_forbidden` de Hospital sólo afecta a «Novedad de cita»; motivo visible con `aria-describedby`; previsualización con negrita y pie; «Aprobada con otra forma: revísala en Meta»; «Enviada hoy · esperando respuesta» (`waiting`); relectura tras enviar o 409; clave nueva al cambiar de cita; «Seguimiento» pasa a «Retomar conversación». |
| UX del agente | Menores: «Las citas de menores las agenda una persona de recepción contigo, como su madre, padre o tutor. ¿Te paso con ella?» con «Otra cosa»; «persona.» y «Persona!» pasan con una persona. |
| Cola de avisos | Pendiente por Meta: insignia «Bloqueado: plantilla pendiente»; un aviso fallido o incierto abre la conversación con prioridad alta. |

### 7.2 Ronda 3 (2026-12-09): revisión de la ronda 2

Rojo pegado en `d5r1-rec-red1.log` (4 rojos: `Expected ("human","urgent")`, `Actual ("agent","normal")`), `d5r1-rec-red2.log`
(el aviso `moved` perdido) y `d5r1-rec-red3.log` (el ChangeTracker envenenado); verde en la suite completa `d5r1-rec-backend.log`:
`Passed: 1912, Failed: 0, Total: 1912`. Logs en el scratchpad de la sesión de orquestación.

| Hallazgo | Qué cambió |
|---|---|
| Emergencia frente a menor (Important, seguridad clínica) | SRV-13 se evalúa **después** de la respuesta a «¿Es una emergencia?»: «Sí, es mi niña» es el traspaso urgente con el número. Regresión `A_yes_to_the_emergency_question_about_a_child_is_the_urgent_handoff` (4 formulaciones). |
| Aviso `moved` perdido (Important, INV-AVC-1) | La adopción de la línea base y el INSERT del aviso van en una transacción: un fallo deja el inicio anterior y la pasada siguiente avisa. Regresión `A_failed_notice_insert_does_not_adopt_the_move_and_the_next_pass_tells_it`. |
| ChangeTracker envenenado (R-5) | Un fallo de avisos desprende sus filas del contexto; la pasada guarda su estado y dice «No se pudieron revisar los avisos…». Regresión `A_notice_that_cannot_be_saved_never_fails_the_rest_of_the_sync`. |
| Textos | Menores: «Las citas de menores las agenda una persona de recepción contigo, como su madre, padre o tutor.»; RCT-11: «Ya se envió una plantilla hoy; espera la respuesta del paciente.». |
| Sin cambio | `AGENT_DISCLOSURE`, carga contra Hospital mientras Meta no aprueba, página de plantillas dependiente del listado (usa el mismo endpoint de Kapso que ya leía), HD5-2 por la ruta HTTP y política de `state` en `notice` (escalada; Recepción siempre envía «notified»). |

### 7.3 Ronda 4 (2026-12-09): revisión de la ronda 3

Rojo en `d5r3-rec-red.log` (7 rojos: las formulaciones con el «sí» fuera del inicio y la respuesta partida en dos mensajes dan
`Expected ("human","urgent")`, `Actual ("agent","normal")`; el aviso `moved` aborta la pasada con `Npgsql.NpgsqlException : Fallo simulado`);
mutante de SRV-13 sin la excepción de emergencia en `d5r3-rec-mutant.log` (`Assert.DoesNotContain() Failure`); verde en
`d5r3-rec-green.log` (AgentGuard + AppointmentNotice, 486/486) y en la suite completa `d5r3-rec-backend.log`: `Passed: 1919, Failed: 0, Total: 1919` (1912 + 7 nuevas).

| Hallazgo | Qué cambió |
|---|---|
| «Es mi niña, sí» pierde ante SRV-13 (Important, seguridad clínica) | La respuesta a «¿Es una emergencia?» es `AgentGuard.AnswersEmergency`: `Affirms` o un «sí» en cualquier lugar o un «si» final. Mientras la pregunta espera respuesta SRV-13 no aplica: lo que no es «sí» va al modelo con la pregunta. Ante la duda gana la emergencia (un traspaso urgente de más cuesta un minuto de una persona). Regresiones: la teoría con «Es mi niña, sí», «Mi bebé, sí», «mi hijo de 3 años sí está muy mal», «es mi nena si»; `A_child_named_while_the_emergency_question_is_open_is_not_SRV13`. |
| Respuesta partida en dos mensajes (Important, seguridad clínica) | La pregunta se busca contra `before` (el mensaje del agente antes del turno) y la respuesta en todo el turno, como `alarm`. Regresión `A_yes_to_the_emergency_question_split_over_two_messages_is_the_urgent_handoff` («Sí» + «es mi niña», «si» + «mi bebé tiene 2 meses»). |
| Conexión caída en `Observe` | El filtro toma `Npgsql.NpgsqlException` (incluye `PostgresException`): un fallo transitorio cuenta un aviso fallido y no aborta la pasada. La prueba simula una `NpgsqlException`, que es lo que lanza `ExecuteSql*`, y comprueba `ReminderSyncError`. |
| Criterios que citaban textos viejos | RCT-11 (`recontacto-con-plantilla.md`) y SRV-13 (`agendar-por-servicio.md`, `reception-agent.md`) citan el texto construido y la enmienda. |

### 7.4 Ronda B (2026-12-09): decisión del consejo d5

Los Important de las rondas 3 a 5 eran una sola clase de bug: el orden emergencia > menor > resto repartido en comprobaciones sueltas
sobre entradas distintas y en dos sitios. La ronda B lo reemplaza por `AgentGuard.Triage(turn, emergencyOpen) -> Urgent | Minor | Model`
(SRV-15) y retira la enmienda de la ronda 3 de SRV-13. `AgentRuntime` decide sólo con su resultado (urgente arriba, menor en su sitio
de siempre, tras la petición explícita de persona) y el error de herramienta `forOther` sale de `AgentGuard.OtherError(triage)`.

Criterio de salida (todo se cumple):

| | Criterio | Resultado |
|---|---|---|
| (i) | Theory `TriageTable` ≥ 16 filas, una por Important de las rondas 1–5 con la ronda citada | 29 filas en `AgentTriageTests` |
| (ii) | `ForMinor`, `AnswersEmergency`, `NamesEmergency` cero veces en `AgentRuntime*.cs` | 0 |
| (iii) | Recorrido con modelo falso que llama a `propose_action`: «No, quiero una cita para mi hijo de 6 años» con la pregunta abierta sin «propio WhatsApp», sin `proposal:*` y con la oferta SRV-13; «Sí» + «es mi niña» partido ⇒ traspaso urgente | verde |
| (iv) | Mutantes M1 (minor antes que urgent), M2 (`!emergencyOpen` en (c)), M3 (`OtherError` ignora Minor) muertos | 21, 6 y 1 rojos |
| (v) | Recepción 1919 + N, 0 rojos, EVD-5 sin cambio | `Passed: 1952, Failed: 0, Total: 1952` (+33: 29 filas, 2 pruebas puras, 3 recorridos; −1 la prueba retirada de la ronda 3) |
| (vi) | Revisión adversaria sólo sobre el diff de Triage, su cableado y el error de herramienta; un Important cuenta si es una fila que falla | pendiente |

**Salida C preacordada**, sin nueva deliberación: si la revisión trae un Important que exige reordenar o una cuarta ruta, o un segundo
Important de clasificación, o la misma puerta falla dos veces: con «¿Es una emergencia?» abierta todo lo que no sea un «no» puro va a
una persona (urgente si hay `AnswersEmergency`) y nunca al modelo; un menor va siempre a una persona. Después se fusiona. No hay ronda 6.

Recortes que no bloquean: sesgo de `SaysYes` asumido y en la cola del dueño (OQ-D5-8); candado consultivo de la pasada de avisos como
límite conocido, ticket D5-T1 (`aviso-de-cambio-de-cita.md`); `for_whom`/`forChild` es de D4, que extiende `Triage` (Minor pasa a ser el
flujo del tutor) en vez de añadir otro parche; deploy, `backend:live`, Playwright RCT-14/AVC-13/15, SRV-12 en vivo y evals reales
siguen pendientes y escalados antes de cualquier deploy.

### 7.5 Salida C (2026-12-09)

La ronda B no cerró: la revisión trajo un Important de clasificación (el turno vacío cuando un mensaje `system` queda detrás del
paciente) y el verificador, que el cableado del error de herramienta con un menor es inalcanzable. Se aplica la salida C sin nueva
deliberación:

| Cambio | Dónde | Prueba |
|---|---|---|
| Con «¿Es una emergencia?» abierta, todo lo que no sea un «no» puro o un toque ⇒ `Urgent` (traspaso urgente con el número); toda duda entre emergencia y menor va a una persona, nunca al modelo. `AnswersEmergency`/`SaysYes` se retiran: un «sí» es sólo un caso de «no es un no» | `AgentGuard.Triage` (b) | `TriageTable` 38 filas (+9: «el martes en la tarde», «No, ¿qué hay mañana?», «No» + «pero me duele mucho», «No» + menor, «Me duele muchísimo, no aguanto», «no» + «No.», la pregunta cerrada con «el martes en la tarde», toques CONFIRMAR y «no» con la pregunta abierta); `An_answer_that_is_not_a_plain_no_…` |
| Un menor va siempre a una persona: `Handoff` en vez de la oferta declinable | `AgentRuntime.cs` | `Minor_goes_to_a_person_and_is_never_told_to_write_from_another_whatsapp` |
| El turno no lo corta un recordatorio o aviso (`system`) guardado después del paciente | `AgentRuntime.cs` (turno) | rojo antes del arreglo en los tres recorridos con mensaje `system` posterior (`("human","normal")`, `Unexpected hospital request`, `"normal"`); verdes después |

Rojo pegado (`backend-d5c-red.log`, filtro Triage+Guard+Waiting): `Failed: 14, Passed: 475, Total: 489`. Verde, suite completa
(`backend-d5c-full.log`): `Passed!  - Failed:     0, Passed:  1965, Skipped:     0, Total:  1965` (1952 + 13). Hospital no cambia.

Fuera del diff, sin bloquear: con un menor `forOther`/`OtherError(Minor)` en `AgentRuntime.Tools.cs` sigue siendo inalcanzable (el menor
sale antes del modelo); queda como defensa. Revisión adversaria sobre esta salida: no hay ronda 6, se fusiona.
