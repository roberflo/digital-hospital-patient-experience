# Ola 37 — usabilidad de la bandeja (Recepción)

Origen: auditoría de usabilidad en vivo (API simulada, capturas a 1280, 1440 y 360 px). Sólo
`frontend/`; ningún contrato de API cambia.

**Estado: verde, lista para publicar** (2026-11-26; el dueño autorizó publicar a `main` cuando
quedara verde). Commits en `ux/ola37`: `03fc9e4` (ola), `8e19c0e`, `9bd3f2a` (revisiones 1 y 2) y el
de la 3.ª revisión con la corrida e2e. `npm test` contra el stack (Docker, Keycloak): **163 pasan,
1 omitida (AT-10b en `mobile`, por diseño), 0 fallan** (`docs/verification.md`). Siguen abiertas
como decisiones del dueño o backend las de §Pendientes (borrador ante `uncertain`, rastro y
redactor a la vez sólo desde 1280 px, repetición por clave en el backend); la sesión del dueño de
plataforma con claves (R37-14) sólo tiene prueba unitaria.

## Criterios

| # | Criterio | Cómo se prueba |
|---|---|---|
| R37-1 | Encima del hilo hay **una barra** con responsable, estado del agente, «Tomar conversación»/«Activar agente», el rastro y las acciones; el rastro «Qué hizo el agente aquí» abre una hoja lateral (Sheet); respuestas guardadas y nota interna quedan tras controles compactos del redactor. Con la conversación de Ana (auditoría) se ven ≥ 3 mensajes a 1280×800 y ≥ 5 a 1440×900, con el redactor visible. El umbral de la tercera columna sigue en 1280 (MR-58). | Capturas antes/después a 1280×800, 1440×900 y 360; conteo de burbujas visibles en el navegador. Pruebas existentes del rastro (AT-3/4/6/10) reescritas al contrato nuevo (contenido de la hoja). |
| R37-2 | Si el envío vuelve `failed` (o cualquier estado distinto de `sent`) el borrador se conserva; sólo se vacía si se envió. «Reintentar» se ofrece en **la última** burbuja propia, si es texto y falló, **una vez**, con **clave de idempotencia determinista por mensaje** (`retry:<id>`): dos pestañas o un reintento en vuelo envían una sola vez. Un error (401/409/red) devuelve el botón; un envío que sale con el mismo texto lo retira al momento y vacía ese mismo borrador. | `ui-tests`: `R37_2_*`, `I_2_*`, `M_a_*`, `M_e_*`; e2e R37-2 (no corrida); navegador. |
| R37-3 | Con la ventana de 24 h cerrada el aviso ofrece pasos que existen: «Llamar» (`tel:` con el número en formato WhatsApp), «Nota interna» y «Posponer 1 día» (el mismo `PATCH /workflow` que la gestión). ~~Sin envío de plantillas.~~ **Enmendado por D5 (RCT-14, [recontacto-con-plantilla.md](recontacto-con-plantilla.md)):** el aviso ofrece además las plantillas del catálogo de recontacto, con su estado en Meta, en dos acciones. | `ui-tests`: `R37_3_*`. |
| R37-4 | Desde «Citas en Hospital» de la conversación: «Nueva cita» abre el diálogo de la Agenda con el contacto preseleccionado, sin salir de la bandeja; cada cita programada ofrece «Reprogramar» con el mismo diálogo. El formulario existe una sola vez (`AppointmentDialog`). | `ui-tests`: `R37_4_*` (diálogo con paciente preseleccionado; botones en la lista). |
| R37-5 | La burbuja de un archivo muestra su `mediaName`; el diálogo «Guardar en el expediente» nombra el archivo (y muestra la miniatura si es imagen); al guardar, aviso propio «Guardado en el expediente de {paciente}». | `ui-tests`: `R37_5_*`. |
| R37-6 | La bandeja con error y sin datos muestra un estado de error con «Reintentar», nunca el spinner eterno; sin conexión (`navigator.onLine` + eventos `online`/`offline`) aparece «Sin conexión; lo que ves puede estar desactualizado». | `ui-tests`: `R37_6_*`; captura del estado. |
| R37-7 | ~~La tarjeta «Esperando a tu equipo» del Inicio abre la bandeja filtrada por quién atiende = personas (`status=human`).~~ **Enmendado por RB-2e** ([backend-ola37.md](backend-ola37.md)): la tarjeta cuenta y abre «Necesitan respuesta» (`needsReply=true`); `?status=human` en la dirección sigue abriendo «Personas». | `server-tests`: `modeFromUrl`; `ui-tests`: `R37_7_*` (enlace de la tarjeta). |
| R37-8 | La cabecera del chat tiene «Resolver», con el mismo `PATCH /conversations/{id}/workflow` que la gestión; no aparece si ya está resuelta. | `ui-tests`: `R37_8_*`. |
| R37-9 | ⌘/Ctrl+Enter envía (la pista lo dice); el primer elemento enfocable de la bandeja es el enlace «Ir a conversaciones» (skip link, antes de la barra lateral). | `ui-tests`: `R37_9_*`; Tab en el navegador. |
| R37-10 | Los avisos (toasts) salen arriba al centro y no tapan «Enviar». | Captura. |
| R37-11 | `app/not-found.tsx` en español y con la marca; `/llamar/[numero]` completa con `whatsAppPhone` sólo un número salvadoreño (8 dígitos, o 503 y 8); 911, 132, `+1…`, `00…` van tal cual. | Captura de una ruta inexistente y de `/llamar/70001111`. |
| R37-12 | En «Números de este hospital» cada número lleva insignia Activo/En pausa (`Channel.enabled`); el enlace interno «Números» de la bandeja ya no lleva ↗. | Captura de `/whatsapp`; revisión del código. |
| R37-13 | A 360 px «Buscar» y «Archivos» van a un menú «…» y el nombre del contacto no se corta. | Captura a 360. |
| R37-14 | Al administrador de la clínica no se le muestran nombres de variables de entorno: «Falta que el operador de la plataforma termine la instalación de WhatsApp» (o «del agente»); las claves sólo para la sesión del dueño de plataforma (`platform.sub` en la sesión). | `ui-tests`: `R37_14_*`. |

## Anti-criterios (sería un defecto)

- Perder el borrador de un mensaje que no salió.
- Reenviar al paciente un texto ya enviado: reintento ofrecido en una burbuja que no es la última, dos
  veces, o con una clave distinta en cada intento del mismo mensaje.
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
- **R37-2** `draftAfterSend`; «Reintentar» en el último mensaje propio de texto `failed`, una vez,
  con clave `retry:<id>` (revisiones I-2 y M-a; el servidor devuelve el mensaje existente si la clave
  se repite, `backend/ConversationService.cs:14`).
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
  números salvadoreños (8 dígitos, o 503 y 8; 2.ª revisión I-B): aplicarlo tal cual convertía **911
  en +911** (el agente ofrece el teléfono de emergencias por este enlace).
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

## Revisión adversaria de `03fc9e4` (3 Important, 6 Minor, 5 nits)

| # | Qué cambió | Rojo (mensaje) | Verde |
|---|---|---|---|
| I-1 | e2e rotas por la ola, puestas al contrato nuevo con la misma fuerza (ver lista abajo); «El responsable o un administrador puede transferirla.» vuelve a pintarse como texto (`team-workspace.tsx`). | — (e2e no corridas) | navegador: texto visible (`despues/revision-I1-responsable-1440.png`) |
| I-2 | `retryTarget`: «Reintentar» sólo en el **último** mensaje propio, si falló, es texto y no se reintentó ya; `draftAfterRetry` vacía el borrador si el reintento salió y su texto es el mismo. | `I_2_only_the_last…`: `AssertionError: una fallida vieja no — actual: 'a' expected: null`; `I_2_two_failed…`: `actual: 2 expected: 1`; `I_2_a_retry…`: `actual: 'Le confirmo ' expected: ''` | ✔ ui; navegador: 1 POST, borrador vacío, sin botón después |
| I-3 | El rastro es una hoja **no modal** (`modal={false}`, sin robar el foco, no se cierra al escribir fuera), de 320 px sobre la columna de contexto. | sin prueba de nodo posible (portal); e2e AT-7 ahora escribe en el redactor con la hoja abierta | navegador a 1280/1440/1920: se escribe con la hoja abierta, «Enviar» no queda tapado, Espacio en el disparador la cierra (AT-10) |
| M-1 | `callNumber` completa sólo exactamente 8 dígitos; lo demás va tal cual. Aserción de `format.test.ts` cambiada **a propósito** al contrato de la revisión (`50370001111` ya no gana «+»). | `actual: '+50370001111' expected: '50370001111'` | ✔ server |
| M-2 | `useAppointmentRequest` vive en `CalendarView` y `PatientAppointments` y se pasa por prop: cerrar y reabrir el diálogo conserva la clave. `nextRequest` es la regla. | `M_2…`: dos claves distintas para el mismo cuerpo | ✔ ui |
| M-3 | `ContactPicker` acepta `contactId` y elige ese contacto entre los del paciente. | `M_3…`: `did not match /<option[^>]*value="k-1"[^>]*selected=""/` | ✔ ui |
| M-4 | Cableado: `InboxView` con lectura fallida (caché de SWR con error) pinta el vacío con «Reintentar»; `InboxView` con `?status=human` arranca en «Personas»; `AppointmentForm` (el formulario, separado del diálogo para poder leerlo) llega con el contacto elegido. Lo que exige clic va a e2e nuevas: R37-2 (texto conservado en el textarea real y vaciado tras reintento), R37-4, R37-7. | R37-6: verde desde el inicio (el cableado existía; queda como regresión); R37-7: `did not match /aria-pressed="true"…>Personas/`; R37-4: `actual: ''` | ✔ ui |
| M-5 | `mejoras-revision-2026-10.md` MR-45 nombra `status`; al cambiar el filtro a mano, `status=` sale de la URL. | e2e R37-7 (no corrida) | navegador previo + e2e |
| M-6 | El motivo de la transferencia es un botón con `aria-expanded` que lo despliega completo. | `M_6…`: `did not match /<button[^>]*aria-expanded="false"…ibuprofeno/` | ✔ ui; navegador (`revision-M6-motivo-abierto-1440.png`) |
| Nit 1 | Las acciones del aviso de ventana cerrada se llaman «Nota interna: ventana de WhatsApp cerrada» y «Posponer 1 día: ventana de WhatsApp cerrada». | `NIT_1…`: `did not match /aria-label="Nota interna: ventana…"/` | ✔ ui |
| Nit 2 | La región viva del banner sin conexión está siempre montada. | `NIT_2…`: sin `role="status" aria-live="polite"` | ✔ ui |
| Nit 3 | Con el chat abierto bajo 1024 px el skip link no se ofrece (`globals.css`). | — | navegador: `display: none` a 360 |
| Nit 4 | La pista «⌘/Ctrl+Enter envía» vuelve al texto de ayuda visible (fuera del placeholder). | cubierto por `R37_9…` | ✔ |
| Nit 5 | No hecho: los nombres `KAPSO_*` son constantes de `lib/first-steps.ts` y ya no se pintan para la clínica; quitarlos del bundle no es trivial. | — | — |
| 1280 | «Resolver» es icono (nombre accesible y `title`) por debajo de 1440 px. | — | navegador: nombre sin cortar a 1280/1440/1920; mensajes visibles 3/5/7 |

## Segunda revisión de `8e19c0e` (2 Important, 7 Minor, nits)

| # | Qué cambió | Rojo (mensaje) | Verde |
|---|---|---|---|
| I-A | Hoja del rastro no modal **sólo** con columna de contexto (`wide`, ≥1280); por debajo, modal como antes. AT-7 enmendado en `docs/agent-trail.md`. | sin prueba de nodo (portal); e2e AT-7/AT-10 reescritas | navegador: 1440 sin overlay y foco quieto; 1024 y 390 con overlay, foco en la hoja, Escape devuelve el foco al disparador (`despues/revision2-rastro-{1440,1024,390}.png`) |
| I-B | `callNumber`: `^\d{8}$` → `+503…`; `^503\d{8}$` → `+…`; lo demás tal cual. Aserción devuelta a `'+50370001111'`; casos `50322220000` y `0050322000000`. | `actual: '50370001111'` (esperado `'+50370001111'`) | ✔ server |
| M-a | Reintento con clave `retry:<id>` (leído: `ConversationService.Send` devuelve el existente si `RequestKey` se repite); un error no marca el botón como usado. | `M_a…`: `actual: '383955c1-…' expected: 'retry:m-1'` | ✔ ui; navegador: 409 → el botón vuelve; segundo intento con la misma clave `retry:m7` |
| M-b | **No cambiado** (borrador conservado ante `uncertain`): decisión del dueño, en §Pendientes. | — | — |
| M-c | `onCloseAutoFocus` no devuelve el foco al disparador si la hoja no modal se cierra mientras se escribe. | — | navegador: Escape escribiendo a 1440 deja el foco en «Mensaje al paciente» |
| M-d | Región viva `role="status"` que dice «Rastro del agente abierto.»; en modal el foco entra a la hoja y se anuncia su título. | `M_d…`: sin `role="status" aria-live="polite"` | ✔ ui; navegador |
| M-e | Un envío que sale retira al momento el reintento de las burbujas fallidas con el mismo texto (`settledBy`). | `M_e…`: `actual: [] expected: ['a']` | ✔ ui |
| M-f | e2e R37-2 espera el aviso antes de mirar el textarea. | — | e2e no corrida |
| M-g | e2e MR-56 al contrato nuevo + enmienda en `mejoras-revision-2026-10.md`. | — | e2e no corrida |
| Nit | Fila R37-2 y anti-criterio reescritos; la preselección de `ContactPicker` avisa al padre (`onChange`); un canal sin `enabled` no lleva insignia. | — (efecto y campo ausente: sin prueba de nodo) | tsc/lint |

## Tercera revisión de `9bd3f2a` y primera corrida e2e

Primera corrida contra el stack (Docker, Keycloak): **155 pasan, 7 fallan**
(`e2e-recepcion-1.log`). Tras los arreglos, `npm test` completo: **163 pasan, 1 omitida, 0 fallan**.
Causa y decisión por rojo:

| Rojo | Causa | Decisión |
|---|---|---|
| MR-47 (`desktop`, `mobile`) | El motivo de la transferencia, dentro del botón desplegable (M-6), compartía nodo de texto con « · hora»: `getByText(reason, { exact: true })` no encontraba un elemento cuyo texto fuera sólo el motivo. | **Producto:** el motivo va en su propio `<span>` (se lee y se encuentra entero). La prueba no cambia. |
| MR-56 (`desktop`, `mobile`) | (a) `toHaveClass(/sr-only/)` miraba el `<h1>`, pero `sr-only` está en el contenedor; (b) `globals.css` ponía `[data-page-heading]` en `display:none` bajo 64rem con chat abierto: en el teléfono el `h1` salía del árbol de accesibilidad, contra R37-1. | **Producto:** la regla excluye el encabezado `sr-only` (`:not(.sr-only)`). **Prueba** reescrita al contrato y renombrada: `h1` presente por rol (que excluye lo oculto) antes y después de abrir el chat, en los dos anchos; miga de pan visible. |
| `reminders.spec.ts:6` (`desktop`, `mobile`) | Tres acciones seguidas (Activar, Pausar, Usar plantillas) dicen «Recordatorios actualizados» dentro de los 4 s del aviso; `getByText` en modo estricto ve 2–3. **No es de la ola:** se reconstruyó la web con el `Toaster` de `main` (`bottom-right`) y el mismo spec falló igual («resolved to 2 elements», `desktop` y `mobile`); `appointment-reminders.tsx` no cambia en la ola. | **Prueba:** `.first()` (sonner pone el más nuevo primero) con el porqué escrito en el spec. |
| `crm.spec.ts:122` (`mobile`) | **Regresión de R37-10:** en el teléfono el aviso arriba ocupa todo el ancho sobre la cabecera; el puntero sobre «Abrir menú» lo expande y sonner pausa su temporizador al pasar el puntero: el aviso no se va y tapa el botón. | **Producto:** `mobileOffset={{ top: 64 }}`: en el teléfono el aviso queda bajo la cabecera de 56 px. En escritorio sigue arriba al centro (no tapa «Enviar»). |

Tercera revisión:

| # | Qué cambió | Rojo | Verde |
|---|---|---|---|
| M-1 | Backend, no tocado: en §Pendientes. | — | — |
| M-2 | §Pendientes: leer el rastro y escribir a la vez sólo desde 1280 px, decisión del dueño. | — | — |
| M-3 | e2e AT-10b a 1440: Enter → `aria-expanded="true"` con el foco en el disparador; Escape desde «Mensaje al paciente» lo deja ahí con el texto. | — | e2e ✔ |
| M-4 | `useEffect` sobre `modal` cierra el rastro al cruzar 1280 px. | — (efecto: sin prueba de nodo) | tsc/lint |
| M-5 | `trailAnnouncement` (función pura) y la prueba renombrada a lo que comprueba: el texto anunciado y que la región existe vacía antes de abrir. | `actual: 'x' expected: 'Rastro del agente abierto.'` | ✔ ui |
| Nits | e2e R37-2 afirma `sent[1] === 'retry:f'`; dependencias del efecto de `ContactPicker`; `Channel.enabled` obligatorio y mock de `whatsapp-connect.spec.ts` con la forma completa. | — | e2e ✔ |

## e2e

Pruebas tocadas o añadidas por la ola (corridas: ver §Tercera revisión y `docs/verification.md`):

- `tests/team.spec.ts` «team assigns multiple conversations…»: el enlace se llama «Números» (sin ↗).
- `tests/team.spec.ts` (mismo archivo, final del primer test): sin cambio; vuelve a pasar porque el
  texto «El responsable o un administrador puede transferirla.» se pinta otra vez.
- `tests/crm.spec.ts` «personal views persist and conversation search filters messages»: en `mobile`
  «Buscar mensajes» y «Mostrar archivos» se abren desde «Más opciones» (`menuitemcheckbox`).
- `tests/crm.spec.ts` (test de confirmaciones, l. ~590): abre «Respuestas guardadas» antes de
  «Administrar respuestas guardadas».
- `tests/crm.spec.ts:51` «Nota interna» exact: sin cambio; con la ventana cerrada ya no hay dos
  botones con ese nombre (nit 1).
- `tests/inbox-ux.spec.ts` MR-48: título «La ventana de WhatsApp está cerrada» y enlace `tel:`.
- `tests/inbox-ux.spec.ts` AT-7: en `desktop` (1440) escribe en el redactor con el rastro abierto;
  en `mobile` (390, hoja modal) cierra la hoja con Escape y luego escribe (2.ª revisión I-A).
- `tests/inbox-ux.spec.ts` AT-10 (360, hoja modal): reescrita al contrato modal — se anuncia como
  `dialog` «Qué hizo el agente aquí» con el foco dentro; Escape la cierra y el foco vuelve al
  disparador con `aria-expanded="false"` (antes: Espacio sobre el disparador, que la hoja modal oculta).
- `tests/inbox-ux.spec.ts` MR-56: reescrita al contrato nuevo — `h1` presente y `sr-only`, miga de
  pan visible, búsqueda oculta en móvil con chat abierto (enmienda en
  `docs/mejoras-revision-2026-10.md`).
- Nuevas en `tests/inbox-ux.spec.ts`: «R37-2 a send that comes back failed keeps the text…» (espera
  el aviso «El mensaje no se envió…» antes de mirar el textarea, M-f), «R37-4 «Nueva cita» in the
  conversation…», «R37-7 «Esperando a tu equipo»…».
- MR-47 sin cambios en la prueba (arreglo de producto).
- `tests/reminders.spec.ts`: `.first()` en el último aviso (fallo previo a la ola, demostrado).
- `tests/whatsapp-connect.spec.ts:100`: el canal simulado lleva su forma completa (`enabled`).
- Nueva: AT-10b (sólo `desktop`).

La vista del dueño de plataforma con claves (R37-14) sigue sin verse en navegador: sólo prueba unitaria.

## Pendientes (fuera de alcance de esta ola)

- Fuente y color primario de Hospital en Recepción: decisión de marca del dueño.
- Plantilla de reapertura con la ventana de 24 h cerrada: no hay endpoint de plantillas (backend).
- `reminderOptOutAt` en la conversación: backend.
- Filtro `needsReply` en servidor: backend.
- `messageId` en el rastro del agente (enlazar el paso con su mensaje): backend.
- **Decisión del dueño (2.ª revisión M-b): borrador ante `uncertain`.** Hoy, si el envío vuelve
  `uncertain` (no sabemos si llegó), el borrador se conserva, como con `failed`. Escenario: Kapso agota
  el tiempo pero sí entregó; la persona pulsa ⌘+Enter otra vez y el paciente recibe el texto dos
  veces (clave nueva por envío desde el redactor). Alternativa: vaciarlo ante `uncertain` y dejar el
  aviso «No sabemos si el mensaje llegó. Revisa el chat antes de reenviar.» como única guía. No se
  cambió: lo decide el dueño.
- **Decisión del dueño (3.ª revisión M-2): rastro y redactor a la vez sólo desde 1280 px.** La
  enmienda de AT-7 (`docs/agent-trail.md`) deja en portátiles de 1024–1279 px la hoja modal: para
  escribir hay que cerrarla. Alternativa: hoja no modal más estrecha o el rastro dentro del hilo.
- **Backend (3.ª revisión M-1, no tocado):** el camino de repetición por clave de
  `backend/WhatsAppEndpoints.cs:15-16` reasigna la conversación y audita «message.sent» a quien
  repite; con la clave `retry:<id>` de R37-2 eso ocurre en cada reintento repetido. Debe devolver el
  mensaje existente sin tocar la conversación ni auditar.
