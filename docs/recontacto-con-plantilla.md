# Volver a escribir con la ventana cerrada (D5 · parte 1, RCT)

Ola D5 de `Hospital/docs/plans/clinica-dental-operable.plan.md` (bloqueante B-9). Petición: «enviar una
plantilla UTILITY aprobada desde la conversación cuando la ventana de 24 h está cerrada (devolver
llamada, mandar presupuesto, avisar cambio), con auditoría y consentimiento». Enmienda R37-3 de
[ux-ola37.md](ux-ola37.md) («Sin envío de plantillas») y el criterio 6 de
[appointment-agent.md](appointment-agent.md) (plantilla fuera de ventana: hasta hoy sólo recordatorios).
Partes hermanas: [aviso-de-cambio-de-cita.md](aviso-de-cambio-de-cita.md) (AVC) y
[agendar-por-servicio.md](agendar-por-servicio.md) (SRV). Medido en `origin/main` `50a99eb`. Plan:
[d5-recontacto.plan.md](d5-recontacto.plan.md).

## Lo que ya existe

- **La ventana bloquea, y bien.** `ConversationService.SendBlock` (`backend/ConversationService.cs:58-64`)
  devuelve `window` cuando `Rules.WithinWindow(conv.LastInboundAt, now)` es falso; `RequireSendable`
  (`:52-56`) lo convierte en excepción para todo `Send` (`:18`). La bandeja lo pinta antes de escribir
  (`WhatsAppEndpoints.cs:126`, `frontend/src/components/chat-panel.tsx:853-890`) con «Llamar», «Nota
  interna» y «Posponer 1 día» (R37-3). **No hay ningún camino de plantilla desde la bandeja.**
- **Plantillas ya se envían, pero sólo desde el worker de recordatorios.** `KapsoClient.ReminderTemplate`
  (`backend/Integrations/KapsoClient.cs:61-72`) busca una plantilla por nombre e idioma en la WABA del
  número (vía Kapso Platform → `business_account_id` → `message_templates`); `ReminderLabels` (`:91-111`)
  exige `APPROVED`, `UTILITY`, `NAMED`, forma y parámetros exactos por ventana, y una salida (`BAJA` o
  el botón «No más recordatorios»); `SendReminder` (`:118-138`) arma el `type=template` con parámetros
  con nombre. Todo está atado a las ventanas de recordatorio (`WindowButtons`, `:79-84`) y a los
  parámetros `hospital/fecha/hora[/telefono]`.
- **Cómo se guarda un envío de plantilla:** `AppointmentReminderService` (`AppointmentReminders.cs:193-213`)
  crea el `Message{Sender="system", Type="template", Body=<texto legible>, RequestKey="reminder:<id>"}`
  antes de llamar a Kapso, `failed` si Kapso responde 4xx, `uncertain` si 5xx/timeout/sin id, y nunca
  reintenta. `UsageReport.cs:50` cuenta `TemplatesSent` sólo con `Sender == "system"`.
- **Idempotencia de envío manual:** `WhatsAppEndpoints.SendMessage` (`:10-32`) y
  `ConversationService.Send` (`:10-49`): `Idempotency-Key` obligatoria, la misma clave con otro cuerpo
  es «Clave de envío reutilizada», auditoría `message.sent` guardada antes de llamar a WhatsApp (M-1).
  Pruebas en `backend.Tests/InboxSendTests.cs` (`RB1_*`).
- **Consentimiento registrado hoy:** sólo `Contact.ReminderConsentAt` (`backend/Models.cs:60`), que pone
  el personal desde la conversación o el paciente con `ACTIVAR RECORDATORIOS`, y que `BAJA`/`STOP`
  borran (`ReminderRules.ConsentCommand`, `AppointmentReminders.cs:47-51`). Su alcance legal está
  abierto (B2 de `Hospital/docs/features/17-agenda-y-citas/recordatorios-whatsapp.spec.md`).
- **Compuertas de envío:** `SEND_ENABLED` / `KAPSO_MANUAL_SEND_ENABLED` (`KapsoClient.CanSend`, `:156`)
  para texto; `REMINDERS_SEND_ENABLED` sólo dentro de `SendReminder` (`:121`).
- Las plantillas versionadas viven en `integrations/kapso/templates/*.json`; ninguna sirve para
  recontactar (todas son de recordatorio).

## Lenguaje

**Recontacto**: un mensaje de plantilla que una persona del equipo manda desde una conversación cuya
ventana de 24 h está cerrada, para que el paciente vuelva a escribir. **No reabre la ventana**: la
ventana sólo se reabre cuando el paciente responde (`LastInboundAt`). **Catálogo de recontacto**: la
lista cerrada, versionada en este repo, de plantillas que la bandeja puede ofrecer; Meta decide si cada
una está aprobada en la WABA del número.

## Invariantes

- INV-RCT-1: una plantilla sólo sale si **en ese momento** Meta (vía Kapso) la reporta `APPROVED`,
  categoría `UTILITY`, en el idioma del inquilino, con exactamente los parámetros del catálogo. Se
  comprueba en el envío, no sólo al listar.
- INV-RCT-2: ningún parámetro de una plantilla de recontacto es texto libre escrito por una persona;
  todos los pone el sistema (nombre del hospital) o salen de un dato estructurado elegido de una lista
  (una cita del paciente leída de Hospital).
- INV-RCT-3: una `Idempotency-Key` produce como mucho un envío a Kapso; un resultado `uncertain` nunca
  se reintenta solo.
- INV-RCT-4: sin la autorización que exige OQ-D5-2 (hoy: `Contact.ReminderConsentAt != null`) no sale
  ninguna plantilla, y la negativa no cambia la conversación (ni asignación, ni estado, ni agente).
- INV-RCT-5: todo envío (enviado, fallido o incierto) deja exactamente una fila `Audit` con el sujeto
  de la persona y una `Activity` en la conversación, guardadas **antes** de llamar a Kapso.

## Catálogo inicial (propuesto; texto final sujeto a Meta)

Todas `UTILITY`, `NAMED`, `es`, `BODY` + `FOOTER` «Si no deseas recibir estos mensajes, responde
BAJA.», sin botones, sin encabezado, sin URL.

| Nombre | Para qué | Cuerpo | Parámetros |
|---|---|---|---|
| `recepcion_seguimiento_v1` | Devolver llamada / retomar | «Hola, te escribimos de *{{hospital}}* para dar seguimiento a tu mensaje. Responde aquí cuando puedas y seguimos la conversación.» | `hospital` (sistema) |
| `recepcion_presupuesto_listo_v1` | Mandar presupuesto | «Hola, tu presupuesto de *{{hospital}}* está listo. Responde a este mensaje y te lo enviamos por aquí.» | `hospital` (sistema) |
| `recepcion_cita_novedad_v1` | Avisar cambio, a mano | «Hola, hay una novedad sobre tu cita en *{{hospital}}* del {{fecha}} a las {{hora}}. Responde a este mensaje para coordinar.» | `hospital` (sistema), `fecha`/`hora` (de una cita elegida) |

El presupuesto **no** viaja en la plantilla: cuando el paciente responde, la ventana se abre y el
equipo lo envía como hoy (archivo o texto). Así ninguna plantilla lleva montos, tratamientos ni datos
clínicos.

## Criterios

Backend por `WhatsAppEndpoints`/`ConversationService` con el `KapsoClient` real sobre un
`HttpMessageHandler` simulado que registra cada petición (como `InboxSendTests`); Postgres de pruebas de
`backend.Tests`. Navegador por `frontend/ui-tests/chat-panel.test.ts` (unidad de render) y
`frontend/tests/inbox-ux.spec.ts` (Playwright contra la API con Kapso simulado).

| N.º | Criterio | Cómo se prueba |
|---|---|---|
| RCT-1 | Existen los tres JSON del catálogo en `integrations/kapso/templates/` con la forma de la tabla; un validador `KapsoClient` por plantilla de recontacto acepta exactamente esa forma (BODY + FOOTER con `BAJA`, parámetros exactos) y rechaza: otro parámetro, un encabezado, botones, URL, categoría distinta de `UTILITY`, estado distinto de `APPROVED`, `parameter_format` distinto de `NAMED`. | Teoría nueva en `backend.Tests/InboxSendTests.cs` (o fichero `TemplateOutreachTests.cs` en el mismo proyecto) que carga cada JSON del repo y cada mutación inválida como `JsonElement` y llama al validador real. Ejercita el validador nuevo, no `ReminderLabels`. |
| RCT-2 | `GET /api/conversations/{id}/templates` devuelve, por cada plantilla del catálogo, `name`, `purpose`, `status` reportado por Meta (`APPROVED`, `PENDING`, `REJECTED`, `PAUSED`, `DISABLED` o `NOT_FOUND`), `ready` (pasa RCT-1) y la **previsualización** con los parámetros del sistema ya puestos. Usa la WABA del canal de **esa** conversación. Una sola lectura a Kapso por petición (lista de la WABA, no una por nombre). | Prueba nueva: el Kapso simulado responde una lista con una aprobada, una `PENDING`, una `REJECTED` y falta la tercera; assert sobre el JSON y sobre que el simulado vio una sola `GET …/message_templates` con la WABA del canal de la conversación (dos canales sembrados con WABA distintas). |
| RCT-3 | `POST /api/conversations/{id}/templates` con `Idempotency-Key`, `{name, appointmentId?}` envía a Kapso `type=template` con `name`, `language` del inquilino y `body` con **sólo** los parámetros del catálogo; `hospital` = el mismo nombre que usan los recordatorios (`tenant.Name`, `AppointmentReminders.cs:202`); `fecha`/`hora` = inicio de la cita `appointmentId` en la zona del hospital (`ReminderRules.Local`). | Prueba nueva: cuerpo HTTP capturado por el simulado; `components[0].parameters` exactamente los nombres esperados. |
| RCT-4 | `appointmentId` sólo se acepta para `recepcion_cita_novedad_v1`, y sólo si es una cita **de ese paciente**: el contacto está vinculado (`PatientId`), la cita aparece en `GET v1/agenda/patients/{patientId}` leída con **el token de la persona** (MR-11) tras `GetVerifiedPatientAsync`, y su inicio es futuro. Cualquier otro caso: 400 y cero llamadas a Kapso. | Teoría nueva con un Hospital simulado (como `HospitalCalendarTests`): cita de otro paciente, contacto sin vincular, teléfono distinto, cita pasada, `appointmentId` en otra plantilla, plantilla sin `appointmentId`. Assert: 400 y el Kapso simulado no recibió `POST …/messages`. |
| RCT-5 | Plantilla no lista en el momento del envío (`PENDING`, `REJECTED`, `PAUSED`, `DISABLED`, `NOT_FOUND`, recategorizada a `MARKETING`, forma cambiada): 409 con el estado en el texto («La plantilla está pendiente de aprobación en Meta»), sin `Message`, sin `Audit`, sin `Activity` y sin `POST …/messages`. Aunque `GET …/templates` la hubiera mostrado lista un instante antes (INV-RCT-1). | Teoría nueva: el simulado devuelve `APPROVED` en el `GET` y cada estado malo en la relectura del `POST`. |
| RCT-6 | Sin autorización (OQ-D5-2; hoy `ReminderConsentAt == null`, incluido tras `BAJA`): 409 «El paciente no ha autorizado mensajes por WhatsApp», sin efectos (INV-RCT-4). La bandeja no ofrece el botón y dice por qué; ofrece «Registrar autorización» sólo donde ya existe ese camino. | Backend: prueba nueva con contacto sin autorización y con autorización retirada por `BAJA` (pasar por el webhook real, como `ReminderReplyTests`). Navegador: caso en `ui-tests/chat-panel.test.ts` con `sendBlock.code == "window"` y `templateConsent == false`. |
| RCT-7 | Ventana **abierta**: 409 «La ventana está abierta: responde con un mensaje normal»; las plantillas de recontacto sólo salen con la ventana cerrada. | Prueba nueva con `LastInboundAt = now - 1h`. |
| RCT-8 | Idempotencia (INV-RCT-3): la misma clave y el mismo `{name, appointmentId}` devuelve el `Message` original sin volver a llamar a Kapso, desde cualquier persona; la misma clave con otro cuerpo es 400 «Clave de envío reutilizada»; dos peticiones simultáneas con la misma clave envían una vez. | Copias de `RB1_a_replayed_key_*`, `RB1_a_key_reused_*` y `RB1_two_simultaneous_retries_send_once` sobre la ruta nueva. |
| RCT-9 | Auditoría (INV-RCT-5): una fila `Audit{Action="message.template_sent", Actor=<sujeto>, Resource=<messageId>}` y una `Activity{Kind="response"}` «Plantilla «<propósito>» enviada por WhatsApp.», ambas guardadas antes del `POST` a Kapso; el `Message` queda `Sender="human"`, `Type="template"`, `Body` = la previsualización exacta, `RequestKey` = la clave. | Copia de `RB1_the_send_is_audited_before_whatsapp_is_called` con el simulado que lee la base dentro del handler. |
| RCT-10 | Kapso falla: 4xx ⇒ `Message.Status="failed"` y `Activity{Kind="delivery"}` con el texto por código que ya usa `ConversationService.Send` (`:38-45`); 5xx, timeout o 2xx sin id ⇒ `uncertain` y «Entrega sin confirmar. Comprueba WhatsApp antes de volver a enviar.»; nada se reintenta; la conversación **no** pasa a `human` por un fallo de plantilla si no lo estaba (la persona ya la tenía, `RequireEditable`). | Teoría nueva con 400, 401, 429, 500, timeout y 200 sin `messages[0].id`; assert de estados y de una sola llamada. |
| RCT-11 | Anti-insistencia (asumida A-3): con una plantilla de recontacto `sent` o `uncertain` en esa conversación más reciente que `LastInboundAt` y de hace menos de 24 h, un segundo envío (con otra clave) es 409 «Ya se envió una plantilla hoy; espera la respuesta del paciente» (enmendado en la ronda 2 de D5: quien envió puede ser un colega) y no llama a Kapso. | Prueba nueva con dos claves seguidas y otra con el primero `failed` (ese no cuenta). |
| RCT-12 | Permisos: envía quien puede responder esa conversación (`TeamEndpoints.RequireEditable`): la persona asignada, una sin asignar, o un administrador. Al enviar, la conversación queda asignada a quien envía y el agente pausado, como `SendMessage` (`WhatsAppEndpoints.cs:26`). Otro inquilino: 404. | Teoría nueva con dos inquilinos sembrados y tres miembros (asignado, otro recepcionista, administrador). |
| RCT-13 | Compuerta propia: sin `TEMPLATE_OUTREACH_ENABLED=true` en la API, `POST …/templates` responde 409 «El envío de plantillas está en pausa» sin efectos, y `GET …/templates` devuelve `enabled:false`; la UI no muestra el botón. `SEND_ENABLED`/`KAPSO_MANUAL_SEND_ENABLED` no la sustituyen. | Prueba nueva con y sin la variable en la `IConfiguration` del host de pruebas. |
| RCT-14 | Bandeja, **en dos acciones como máximo** (instrucción del dueño 2026-12-08). Con la ventana cerrada, el aviso de R37-3 muestra en línea las plantillas del catálogo (cuando `enabled` y hay autorización), con su estado legible: «Aprobada», «Pendiente en Meta», «Rechazada en Meta», «No existe en Meta». Sólo las aprobadas son botones activos. **Acción 1:** tocar una abre la confirmación con la **previsualización literal** del mensaje. Para «novedad de cita», la próxima cita del paciente ya viene elegida y se puede cambiar con una lista (no texto). **Acción 2:** «Enviar». Tras enviar, la confirmación se cierra, el mensaje aparece en el hilo como plantilla y el aviso de ventana sigue (la ventana no se reabrió). Teclado, lector de pantalla, ambos temas y 360 px como el resto de la bandeja. | `frontend/ui-tests/chat-panel.test.ts`: render con catálogo mixto; las no aprobadas `aria-disabled`; la cita preseleccionada es la próxima. `frontend/tests/inbox-ux.spec.ts`: recorrido contra la API con Kapso simulado, en escritorio y móvil, que **cuenta los clics** desde el aviso hasta el `POST` (≤ 2 en «seguimiento» y en «novedad de cita» con la cita preseleccionada); captura de la previsualización. |
| RCT-15 | El hilo distingue la plantilla: burbuja con etiqueta «Plantilla» y su estado de entrega (enviado, entregado, leído, fallido, incierto) con los mismos estados de webhook que un mensaje normal (`WhatsAppEndpoints.cs:263`). | Caso en `ui-tests/chat-panel.test.ts` con `type="template"`, `sender="human"`. |
| RCT-16 | El reporte de uso cuenta las plantillas de la bandeja en `TemplatesSent` y no en `HumanReplies`. | Extensión de `backend.Tests/UsageReportTests.cs`: una plantilla de bandeja y un texto humano ⇒ `TemplatesSent == 1`, `HumanReplies == 1`. |
| RCT-17 | `docs/inbox.md` y `docs/deployment.md` documentan la ruta, `TEMPLATE_OUTREACH_ENABLED`, el catálogo y el paso de operación «subir las tres plantillas a la WABA de cada clínica y esperar `APPROVED`». R37-3 de `ux-ola37.md` queda enmendado con referencia a este fichero. | Revisión del diff; ningún test. |
| RCT-18 | Aviso de asistente automático (OQ-D5-5, instrucción del dueño 2026-12-08). El primer mensaje del **agente** (`Sender="agent"`) en una conversación sin otro mensaje del agente en las 24 h anteriores empieza con «Soy el asistente automático de *<tenant.Name>*. Escribe PERSONA para hablar con alguien.». Eso incluye la respuesta del agente a un paciente que contesta una plantilla. Los demás mensajes de esa sesión no lo repiten. Escribir `persona` (sin distinguir mayúsculas ni espacios alrededor) pasa con una persona, igual que el botón PERSONA. El aviso no rompe la idempotencia: repetir el mismo `Send` devuelve el mismo `Message`. No aplica al número general (`Mode = "reminders"`) ni a mensajes de personas o del sistema. | Prueba nueva `backend.Tests/AgentDisclosureTests.cs` con `AgentHarness` y `NoModel`: primer saludo ⇒ empieza con el aviso; segundo turno ⇒ no; turno 25 h después ⇒ sí; respuesta tras una plantilla RCT ⇒ sí; mismo `Send` con la misma clave ⇒ el mismo `Message`, sin «Clave reutilizada»; `persona` en minúsculas ⇒ traspaso. Eval `alcance-111-aviso-de-asistente` (`match` del aviso). |

## Anti-criterios

- Un campo de texto libre que llene un parámetro de plantilla (nota, motivo, monto, tratamiento, nombre
  del doctor). Es la vía más corta para meter datos clínicos en un mensaje que Meta guarda.
- Ofrecer **cualquier** plantilla aprobada de la WABA: sólo el catálogo del repo.
- Tratar `PENDING` como éxito, mandar otra plantilla en su lugar, o caer a texto libre (anti-criterio de
  `appointment-agent.md`).
- Reintentar un `uncertain`, o borrar el `Message` de un envío fallido.
- Decir en la UI que la ventana «se reabrió» tras enviar la plantilla.
- Mandar el presupuesto (PDF o montos) dentro de la plantilla.
- Reutilizar `REMINDERS_SEND_ENABLED` o `SEND_ENABLED` como compuerta: encender recordatorios no
  autoriza recontactar.
- Dejar que la negativa (consentimiento, ventana, plantilla) asigne la conversación o pause al agente
  (INV-5 de la bandeja).
- Ampliar la autorización por inferencia («escribió antes, entonces aceptó») mientras OQ-D5-2 siga abierta.

## Fuera de alcance (por nombre)

Plantillas de marketing · envíos masivos o por lista · plantillas con botones, encabezado, documento o
URL · que el agente IA mande plantillas · crear/subir plantillas a Meta desde Recepción (sigue siendo
operación) · otros idiomas que `es` · plantillas por clínica con texto propio · aviso automático de
cancelación o cambio (es AVC).

## Preguntas

Las compartidas con AVC y SRV (OQ-D5-1…OQ-D5-8) están en [aviso-de-cambio-de-cita.md](aviso-de-cambio-de-cita.md#preguntas).
Las que tocan esta parte:

- **OQ-D5-1 — bloqueante de encender (Meta + operación).** Aprobación de las tres plantillas en la WABA de
  cada clínica. No frena el código. Contesta: Meta, vía el operador que las sube.
- **OQ-D5-2 — asumida, instrucción del dueño 2026-12-08.** `ReminderConsentAt` basta para un recontacto sobre
  la propia atención (transaccional); el marketing queda excluido. Que el paciente escribiera primero sólo
  abre la ventana: no es consentimiento.
- **OQ-D5-3 — bloqueante de encender (contratos, B1).** Encargados Kapso y Meta.
- **OQ-D5-4 — asumida, instrucción del dueño 2026-12-08.** Ninguna plantilla lleva contenido clínico (A-2, INV-RCT-2).
- **OQ-D5-5 — asumida, instrucción del dueño 2026-12-08.** Aviso de asistente automático (RCT-18).

**Asumidas** (producto, práctica estándar de bandejas WhatsApp Business — Chatwoot, Respond.io —, se
publican y cualquiera puede reabrirlas):

- A-1: catálogo cerrado en el repo, no la lista entera de la WABA.
- A-2: sin parámetros libres (INV-RCT-2); el presupuesto sale tras la respuesta del paciente.
- A-3: una plantilla sin respuesta por conversación cada 24 h (RCT-11).
- A-4: compuerta propia `TEMPLATE_OUTREACH_ENABLED`, apagada por defecto.
- A-5: idioma `es`, tuteo, como las plantillas S5 del número propio.
- A-6: enviar asigna la conversación a quien envía y pausa al agente, como responder.
