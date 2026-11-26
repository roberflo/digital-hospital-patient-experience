# Ola 37 — usabilidad de la bandeja (Recepción)

Origen: auditoría de usabilidad en vivo (API simulada, capturas a 1280, 1440 y 360 px). Sólo
`frontend/`; ningún contrato de API cambia. Estado: **hecha** (2026-11-26), verificada con API
simulada; `pnpm e2e`/stack vivo **no** corridos (Docker apagado).

## Criterios

| # | Criterio | Cómo se prueba |
|---|---|---|
| R37-1 | Encima del hilo hay **una barra** con responsable, estado del agente, «Tomar conversación»/«Activar agente», el rastro y las acciones; el rastro «Qué hizo el agente aquí» abre una hoja lateral (Sheet); respuestas guardadas y nota interna quedan tras controles compactos del redactor. Con la conversación de Ana (auditoría) se ven ≥ 3 mensajes a 1280×800 y ≥ 5 a 1440×900, con el redactor visible. El umbral de la tercera columna sigue en 1280 (MR-58). | Capturas antes/después a 1280×800, 1440×900 y 360; conteo de burbujas visibles en el navegador. Pruebas existentes del rastro (AT-3/4/6/10) reescritas al contrato nuevo (contenido de la hoja). |
| R37-2 | Si el envío vuelve `failed` (o cualquier estado distinto de `sent`) el borrador se conserva; sólo se vacía si se envió. Una burbuja propia de texto con estado `failed` ofrece «Reintentar», que reenvía ese cuerpo con una clave de idempotencia nueva. | `ui-tests`: `R37_2_*` (borrador y botón en la burbuja). |
| R37-3 | Con la ventana de 24 h cerrada el aviso ofrece pasos que existen: «Llamar» (`tel:` con el número en formato WhatsApp), «Nota interna» y «Posponer 1 día» (el mismo `PATCH /workflow` que la gestión). Sin envío de plantillas. | `ui-tests`: `R37_3_*`. |
| R37-4 | Desde «Citas en Hospital» de la conversación: «Nueva cita» abre el diálogo de la Agenda con el contacto preseleccionado, sin salir de la bandeja; cada cita programada ofrece «Reprogramar» con el mismo diálogo. El formulario existe una sola vez (`AppointmentDialog`). | `ui-tests`: `R37_4_*` (diálogo con paciente preseleccionado; botones en la lista). |
| R37-5 | La burbuja de un archivo muestra su `mediaName`; el diálogo «Guardar en el expediente» nombra el archivo (y muestra la miniatura si es imagen); al guardar, aviso propio «Guardado en el expediente de {paciente}». | `ui-tests`: `R37_5_*`. |
| R37-6 | La bandeja con error y sin datos muestra un estado de error con «Reintentar», nunca el spinner eterno; sin conexión (`navigator.onLine` + eventos `online`/`offline`) aparece «Sin conexión; lo que ves puede estar desactualizado». | `ui-tests`: `R37_6_*`; captura del estado. |
| R37-7 | La tarjeta «Esperando a tu equipo» del Inicio abre la bandeja filtrada por quién atiende = personas (`status=human`, el mismo parámetro que la bandeja manda al servidor). | `server-tests`: `modeFromUrl`; `ui-tests`: `R37_7_*` (enlace de la tarjeta). |
| R37-8 | La cabecera del chat tiene «Resolver», con el mismo `PATCH /conversations/{id}/workflow` que la gestión; no aparece si ya está resuelta. | `ui-tests`: `R37_8_*`. |
| R37-9 | ⌘/Ctrl+Enter envía (la pista lo dice); el primer elemento enfocable de la bandeja es el enlace «Ir a conversaciones» (skip link, antes de la barra lateral). | `ui-tests`: `R37_9_*`; Tab en el navegador. |
| R37-10 | Los avisos (toasts) salen arriba al centro y no tapan «Enviar». | Captura. |
| R37-11 | `app/not-found.tsx` en español y con la marca; `/llamar/[numero]` muestra el número con `whatsAppPhone`. | Captura de una ruta inexistente y de `/llamar/70001111`. |
| R37-12 | En «Números de este hospital» cada número lleva insignia Activo/En pausa (`Channel.enabled`); el enlace interno «Números» de la bandeja ya no lleva ↗. | Captura de `/whatsapp`; revisión del código. |
| R37-13 | A 360 px «Buscar» y «Archivos» van a un menú «…» y el nombre del contacto no se corta. | Captura a 360. |
| R37-14 | Al administrador de la clínica no se le muestran nombres de variables de entorno: «Falta que el operador de la plataforma termine la instalación de WhatsApp» (o «del agente»); las claves sólo para la sesión del dueño de plataforma (`platform.sub` en la sesión). | `ui-tests`: `R37_14_*`. |

## Anti-criterios (sería un defecto)

- Perder el borrador de un mensaje que no salió, o reenviar con la misma clave de idempotencia.
- Presentar una lectura fallida de la bandeja como «Todo al día» o como carga infinita.
- Duplicar el formulario de cita o sacar a la persona de la bandeja para agendar.
- Ofrecer «enviar plantilla» con la ventana cerrada (no existe endpoint).
- Esconder el motivo de la transferencia o el aviso del agente (p. ej. «El número está desactivado»).
- Mover el umbral de la tercera columna (1280, MR-58).
- Mostrar `KAPSO_*`/variables de entorno al administrador de la clínica.

## Lo que se hizo, por criterio

- **R37-1** Barra única encima del hilo: responsable (select compacto + «Asignarme»), aviso del agente,
  «Tomar conversación»/«Activar agente», rastro (icono → `Sheet`) y «Acciones». El aviso de
  transferencia pasa a una franja de una línea (`line-clamp-1` desde `lg`, dos en móvil; el motivo
  completo va en `title`, en la tarjeta de la lista y en el rastro). Redactor: respuestas guardadas
  tras un botón conmutador, nota interna como icono, pista de ⌘/Ctrl+Enter en el placeholder. Para
  llegar al número también: la búsqueda de la bandeja se movió a la columna de la lista y el `h1`
  «Bandeja de entrada» quedó `sr-only` (la miga de pan ya lo muestra); en la burbuja, remitente y
  hora comparten una línea; se quitó el separador «Historial de atención».
  Medido con la conversación de Ana (`despues/after1.log`): **1280×800 → 3** burbujas completas,
  **1440×900 → 5**, 1920×1080 → 7, con «Enviar» visible en todas (antes, 1280×800: ninguna).
  Umbral de la tercera columna sin tocar (1280).
- **R37-2** `draftAfterSend`; «Reintentar» en la burbuja propia de texto `failed` reenvía ese cuerpo
  (clave nueva: `api()` genera una por llamada; verificado en navegador: dos POST, claves distintas).
- **R37-3** Aviso «La ventana de WhatsApp está cerrada» con «Llamar» (`tel:+503…`), «Nota interna» y
  «Posponer 1 día» (`PATCH /workflow` `state=snoozed`).
- **R37-4** El formulario de cita se extrajo a `AppointmentDialog` (`calendar-view.tsx`), usado por la
  Agenda y por «Citas en Hospital» de la conversación («Nueva cita» en la cabecera de la sección,
  «Reprogramar» por cita `booked`/`not-recorded`), con el contacto preseleccionado.
- **R37-5** Nombre del archivo en la burbuja; el diálogo dice «{archivo}» y muestra la miniatura si es
  imagen; aviso «Guardado en el expediente de {paciente}» (`FormDialog` ganó `success` y
  `description: ReactNode`).
- **R37-6** `listStatus`: error sin datos → estado «No pudimos cargar las conversaciones» con
  «Reintentar»; con datos viejos, el error va arriba. Banner sin conexión con `navigator.onLine`.
- **R37-7** La tarjeta es un enlace `/?view=inbox&status=human`; la bandeja lee `status` (`modeFromUrl`)
  y no aplica el «número propio» del doctor, para que la lista sea la que cuenta la cifra.
- **R37-8** «Resolver» en la cabecera (`PATCH /workflow` `state=resolved`); en móvil, en el menú «…».
- **R37-9** ⌘/Ctrl+Enter (`sendsOnKey`, `aria-keyshortcuts`); «Enter» solo sigue siendo salto de
  línea. `SkipLink` en `Workspace`, primer Tab; Enter lleva el foco a la lista (`#conversaciones`).
- **R37-10** `Toaster` en `top-center` (medido: el aviso queda en y=24, «Enviar» en y=839).
- **R37-11** `app/not-found.tsx`. En `/llamar` se usa `callNumber`, que aplica `whatsAppPhone` sólo a
  números de 8+ dígitos sin «+»: aplicarlo tal cual convertía **911 en +911** (el agente ofrece el
  teléfono de emergencias por este enlace).
- **R37-12** Insignia Activo/En pausa por número; «Números ↗» → «Números». También salieron «Ver
  equipo ↗» (la barra lateral ya tiene Equipo) y el ↗ del botón «Tomar conversación».
- **R37-13** A 360: «Buscar», «Mostrar archivos» y «Resolver» en «…»; el avatar de la cabecera se
  oculta bajo `sm`. Medido: el nombre ya no se corta.
- **R37-14** Texto «Falta que el operador de la plataforma termine la instalación de WhatsApp» (o «del
  agente»); las claves sólo si la sesión es del dueño de plataforma (`platformSubject()`, el
  `platform.sub` que ya publica `/api/auth/session`).
- Movimiento reducido: las hojas (`Sheet`) no se deslizan con `prefers-reduced-motion`
  (`globals.css`); el estado abierto/cerrado no cambia.

## Rojo y verde

Rojos corridos con stubs que reproducían el comportamiento de hoy (para que fallaran por la razón
correcta, no por un export inexistente):

| Prueba | Rojo (mensaje) | Verde |
|---|---|---|
| `R37_2_the_draft_is_emptied_only_when_the_message_went_out` | `Expected values to be strictly equal: actual: '' expected: 'Le confirmo'` | ✔ |
| `R37_2_a_failed_text_of_the_team_offers_retry_…` | `AssertionError: burbuja fallida` | ✔ |
| `R37_3_a_closed_window_offers_call_note_and_snooze_…` | `The input did not match the regular expression /href="tel:\+50370000000"/` | ✔ |
| `R37_4_a_linked_contact_can_book_from_the_conversation` | `AssertionError: Nueva cita en Citas en Hospital` | ✔ |
| `R37_5_a_file_bubble_names_its_file` | `The expression evaluated to a falsy value` (sin `laboratorio.pdf`) | ✔ |
| `R37_6_a_failed_read_without_data_is_an_error_not_a_spinner` | `actual: 'loading' expected: 'error'` | ✔ |
| `R37_7_waiting_for_the_team_opens_the_inbox_filtered_by_people` | `actual: undefined expected: '/?view=inbox&status=human'` | ✔ |
| `the inbox reads status= from its address…` (server) | `actual: null expected: 'human'` | ✔ |
| `R37_8_the_chat_header_resolves_…` | `The expression evaluated to a falsy value` (sin botón) | ✔ |
| `R37_9_cmd_or_ctrl_enter_sends_and_the_composer_says_so` | `actual: false expected: true` | ✔ |
| `R37_9_…skip_link…` | `did not match /^<a[^>]*href="#conversaciones"…/` | ✔ (reescrita antes del verde: el enlace vive en `Workspace`, no en `InboxView`) |
| `R37_14_the_clinic_admin_reads_who_finishes_the_install_not_env_names` | `The expression evaluated to a falsy value` | ✔ |
| `R37_14_the_platform_owner_still_sees_the_missing_keys` | verde desde el inicio (guarda: el dueño sigue viendo las claves) | ✔ |
| `callNumber writes a contact number…` (server, R37-11) | `actual: '70001111' expected: '+50370001111'` | ✔ |

Pruebas existentes reescritas al contrato nuevo (no debilitadas): en `ui-tests/chat-panel.test.ts`
AT-3/4/6/10 renderizan `TrailSteps` (el contenido de la hoja) en vez de `AgentTrail defaultOpen`;
`AT_closed…` sigue sobre `AgentTrail` (`aria-expanded="false"`, sin pasos). En
`tests/inbox-ux.spec.ts` (e2e, **no corrido**) MR-48 espera el título nuevo «La ventana de WhatsApp
está cerrada» y el enlace `tel:`.

## Pendiente de verificar

- e2e Playwright contra el stack (Docker apagado). Puntos a mirar: MR-56 (`inbox-ux`) espera el `h1`
  visible en escritorio — ahora es `sr-only` (Playwright lo considera visible: caja 1×1) y la
  búsqueda vive en la columna de la lista; MR-47 espera el texto «Transferida por el agente» (ahora
  «Transferida» + `sr-only` « por el agente»).
- La vista del dueño de plataforma con claves (R37-14) sólo tiene la prueba unitaria; no se levantó
  una sesión de plataforma en el navegador.

## Pendientes (fuera de alcance de esta ola)

- Fuente y color primario de Hospital en Recepción: decisión de marca del dueño.
- Plantilla de reapertura con la ventana de 24 h cerrada: no hay endpoint de plantillas (backend).
- `reminderOptOutAt` en la conversación: backend.
- Filtro `needsReply` en servidor: backend.
- `messageId` en el rastro del agente (enlazar el paso con su mensaje): backend.
