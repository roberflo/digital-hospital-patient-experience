# Evidencia de verificación

Fecha de desarrollo: 2026-10-02 (America/El_Salvador); las filas con otra fecha la dicen. Ejecución local con Docker Desktop; PostgreSQL 17, API .NET 10 y frontend Next.js 16 compilado en Node 22 LTS. Todas las pruebas usan datos sintéticos.

| Capa | Resultado ejecutado | Alcance |
|---|---|---|
| Build API | pasó | `docker compose build recepcion-api`, publicación Release .NET 10 |
| Build frontend | pasó | `docker compose build web`, Next standalone + TypeScript |
| Backend (2026-12-09, TRI D-TRI-R4 paso 1, revisión de la ronda 2: «caer» como verbo del diente, T-105…T-108, `Triage_alone_is_below_main_only_on_the_pinned_rows`, ocho evals de huecos; rama `triage/r4-ronda2` sobre `feat/agent-triage` `cc8d5d9`, no en `main`) | 2359/2359 pasaron: `Passed!  - Failed:     0, Passed:  2359, Skipped:     0, Total:  2359` (+9 sobre 2350). Rojo: «T-105…T-108: se esperaba Urgent y salió Model». Mutante sin la regla (4): la propiedad TRI-17 sigue verde (por construcción), la fijada cae con `["T-50", "T-52", "R-20 abierta"]`. Frontend: typecheck y lint limpios, test:server 51/51, test:ui 62/62 | `COMPOSE_PROJECT_NAME=recepcion scripts/test-backend.sh`; `AgentEvalCasesAreValid` en la suite. El runtime no llama todavía a `Triage`/`MainRoute`/`Cautious` (paso 3) |
| Backend (2026-12-09, TRI D-TRI-R4 paso 1: corrección única, `MainRoute`/`Cautious` y monotonía TRI-17, rama `triage/r4-paso1` sobre `feat/agent-triage` `9a12521`, no en `main`) | 2350/2350 pasaron: `Passed!  - Failed:     0, Passed:  2350, Skipped:     0, Total:  2350` (+303 sobre 2047 de la ronda 3: `TriageTable` T-86…T-104 +19, `DentalSigns` +10, `AgentTriageMonotonyTests` +274 — 102 filas de la tabla + 84 frases de las rondas 1–3 con la pregunta abierta y cerrada + 4 de `MainRoute`); `AgentEvalCasesAreValid` en la suite (144 casos, +4 de huecos conocidos, sin cuota); frontend typecheck y lint limpios, `test:server` 51/51, `test:ui` 62/62. Rojos pegados en el commit | `COMPOSE_PROJECT_NAME=recepcion scripts/test-backend.sh` completo, PostgreSQL temporal; `origin/main` `1f084c6` ya contenido (nada que fusionar) |
| Backend (2026-12-09, TRI pasos 0–2, rama `feat/agent-triage`, no en `main`) | 2010/2010 pasaron: `Passed!  - Failed:     0, Passed:  2010, Skipped:     0, Total:  2010` (+95 sobre la base 1915/1915 medida en `origin/main` `1f084c6` el mismo día: `DentalSigns` +22, `AgentTriageTests` +73); rojos pegados en los commits (`DentalSigns` 16/22, `AgentTriageTests` 50/73 con su `T-n`); `AgentEvalCases` en la suite. Frontend sin cambios, no corrido. Mutantes (TRI-14), recorridos y evals con modelo real **pendientes** | `docs/agent-triage.plan.md` pasos 0–2: señales dentales 12–16 en `AlarmSign` y `AgentGuard.Triage` pura con su tabla; el runtime aún no la llama (paso 3 bloqueado por las enmiendas A, B y C) |
| Backend (2026-12-09, TRI ronda 2: revisión de pasos 1–2, rama `feat/agent-triage`, no en `main`) | 2027/2027 pasaron: `Passed!  - Failed:     0, Passed:  2027, Skipped:     0, Total:  2027` (+17 sobre 2010: `DentalSigns` +8, `TriageTable` T-67…T-74 +8, motivo T-67 +1). Rojo antes del arreglo: `Failed: 11, Passed: 101, Total: 112` (7 `DentalSigns` con «se cayó/perdió/aflojó/al caerse», T-67, T-68, T-69 y el motivo de T-67). Mutantes a mano sobre `TriageTable`: M3 (`TakeLast(3)`) tumba T-43, T-71, T-72; M5 (`Form` ignorado) tumba T-55, T-59, T-73, T-74; edad sólo en meses tumba T-68…T-70; trauma sin «cayó/perdió/aflojó/caerse» tumba T-67. |
| Backend (2026-12-09, `integra/rec-solido` ronda 1 de revisión) | 1908/1908 pasaron: `Passed!  - Failed:     0, Passed:  1908, Skipped:     0, Total:  1908` (+13 sobre 1895: MR-1 y MR-3 con el aviso encendido +4, aviso tras el mensaje de emergencia +3, MEN-2 fuera de las rutas de citas +4, MEN-17 en dos mensajes y sin respuesta de Hospital +2); rojos pegados antes del arreglo; `AgentEvalCases` 8/8; frontend typecheck y lint limpios, `test:server` 51/51, `test:ui` 61/61. Playwright y evals con modelo real no corridos | RCT-18: el aviso nunca precede a un mensaje con «Si es una emergencia» o el número del hospital, ni a uno de derivación o turno fallido (va al final, sin «Escribe PERSONA»); MEN-2: las rutas de citas sin `allowGuardian` (como `main`) |
| Backend (2026-12-09, `integra/rec-solido`: D5 y D4 sólidos) | 1895/1895 pasaron: `Passed!  - Failed:     0, Passed:  1895, Skipped:     0, Total:  1895` (+238 sobre la base 1657/1657 de `origin/main` `50a99eb`); `AgentEvalCases` 8/8 (140 casos, sin cuota); mutante MEN-17 (guarda desactivada) muerto: 3/3 rojos en `ChildPrescriptionTests`; frontend typecheck y lint limpios, `test:server` 51/51, `test:ui` 61/61. Playwright y evals con modelo real no corridos | D5 (RCT, AVC, SRV-1…12, RCT-18) y D4 (MEN-2…6, MEN-17) sin la conversación de menores y urgencias, que queda como en `main` (ver `d5-recontacto.plan.md` y `d4-ninos.plan.md`) |
| Backend (2026-12-09, D5 ronda 2, medido en `feat/d5-recontacto`, no en `main`) | 1906/1906 pasaron: `Passed!  - Failed:     0, Passed:  1906, Skipped:     0, Total:  1906` (+14 sobre 1892); frontend typecheck y lint limpios, `test:server` 51/51, `test:ui` 59/59; `AgentEvalCases` 8/8; evals `dental-006` y `dental-008` 2/2 con el modelo apuntando a un puerto cerrado (las resuelve la guarda, sin cuota). Playwright RCT-14 y AVC-13/15 escritos y listados, **no corridos** (Keycloak). **Pendientes:** Playwright con el stack, SRV-12 vivo contra Hospital local con HD5, pasada real de evals | rama `feat/d5-recontacto`, `docs/d5-recontacto.plan.md` §7.1; `scripts/test-backend.sh` con base temporal en `recepcion-db-1` |
| Backend (2026-12-08, D5 recontacto · avisos · servicio, medido en `feat/d5-recontacto`, no en `main`) | 1892/1892 pasaron: `Passed!  - Failed:     0, Passed:  1892, Skipped:     0, Total:  1892` (+235 sobre la base 1657/1657 medida en `origin/main` `50a99eb` el mismo día); frontend typecheck y lint limpios, `test:server` 51/51, `test:ui` 52/52; `AgentEvalCases` 8/8 sin modelo. **Pendientes:** Playwright con el stack y Keycloak, SRV-12 vivo contra Hospital local con HD5, pasada real de evals (consume cuota) | rama `feat/d5-recontacto` (`docs/d5-recontacto.plan.md` §7); `scripts/test-backend.sh`, PostgreSQL temporal; migración `D5AppointmentNotices` aplicada sólo a esa base temporal |
| Backend (2026-11-29, AGB-3 sin contacto) | 1652/1652 pasaron: `Passed!  - Failed:     0, Passed:  1652, Skipped:     0, Total:  1652` (+1 `TheDayAgendaDropsThePatientContactHospitalPublishes`); frontend typecheck y lint limpios, `test:server` 51/51, `test:ui` 43/43; e2e no corridos | rama `fix/agb3-sin-contacto`: `GetAgendaDayAsync` quita el `contact` que Hospital publica en filas «por avisar», así no llega al navegador ni a Google |
| Ola 37 backend (2026-11-26) | backend `Passed: 1651, Failed: 0, Total: 1651`; frontend typecheck y lint limpios, `test:server` 51/51, `test:ui` 43/43; navegador `npm test` 167 pasaron, 1 omitida, 0 fallaron (`desktop` y `mobile`) | `d217dfc` (RB-1…RB-3, `docs/backend-ola37.md`), stack compose reconstruido desde la rama y Keycloak local de Hospital |
| Backend (2026-10-25) | 1459/1459 pasaron: `Passed!  - Failed:     0, Passed:  1459, Skipped:     0, Total:  1459` | `scripts/test-backend.sh` completo sobre `origin/main` `455da3f`, PostgreSQL temporal |
| Backend (2026-11-26, ola 37 backend tras revisión) | 1651/1651 pasaron: `Passed!  - Failed:     0, Passed:  1651, Skipped:     0, Total:  1651`; frontend: `test:server` 51/51, `test:ui` 43/43, e2e no corridos | `scripts/test-backend.sh` completo en `be/ola37-recepcion` tras la revisión adversaria, PostgreSQL temporal |
| Backend (2026-11-26, ola 37 backend) | 1648/1648 pasaron: `Passed!  - Failed:     0, Passed:  1648, Skipped:     0, Total:  1648` | `scripts/test-backend.sh` completo en `be/ola37-recepcion` (RB-1…RB-3, `docs/backend-ola37.md`), PostgreSQL temporal |
| Frontend (2026-11-26, ola 37 backend) | typecheck y lint limpios; `test:server` 51/51; `test:ui` 41/41; e2e RB-2/RB-3 no corridos | rama `be/ola37-recepcion` |
| Frontend (2026-11-26, ola 37) | typecheck y lint limpios; `test:server` 50/50; `test:ui` 37/37 | rama `ux/ola37` (`docs/ux-ola37.md`) |
| Navegador (2026-11-26, ola 37) | `npm test` completo, Chromium `desktop` (1440) + `mobile` (iPhone 13): **163 passed, 1 skipped, 0 failed** (`163 passed (6.3m)`); la omitida es AT-10b en `mobile` (sólo existe con columna de contexto). Corrida previa: 155 pasan / 7 fallan, causas en `docs/ux-ola37.md` | rama `ux/ola37` contra el stack `recepcion` en contenedores (web reconstruida) y Keycloak; datos sintéticos de demo |
| Frontend (2026-11-14, rastro S1) | typecheck y lint limpios; `test:server` 48/48; `test:ui` 10/10 | rama `feat/rastro-agente-s1`; Playwright: ver la fila siguiente |
| Navegador (2026-11-14, rastro S1) | `AT-1`, `AT-5`, `AT-7`, `AT-8`, `AT-9`, `AT-10`: 12 pasaron (`desktop` y `mobile`); `activity.spec.ts` 8/8 | `5dbb68f` con API en contenedor desechable, web `next start` y Keycloak local de Hospital; rastro simulado con `page.route`; `/?view=activity` carga con el tipo `recovered` |
| Frontend (2026-10-25) | typecheck y lint limpios; `test:server` 34/34 | `455da3f`; Playwright no corrido (pide el stack) |
| Backend (2026-10-17) | 1160/1160 pasaron, 0 fallos, 0 omitidas: `Passed!  - Failed:     0, Passed:  1160, Skipped:     0, Total:  1160` | `scripts/test-backend.sh` completo (filtro `Category!=Eval&Category!=Live`), PostgreSQL temporal real y proveedores simulados, rama `mr/rec-d` sobre `1e16e28` |
| Evals (2026-10-17) | 10/10 pasaron (`Evals: 10/10 pasaron`), sin fallos conocidos | `AGENT_EVAL_FILTER=urgencia-11 AGENT_EVAL_PROVIDER=openai AGENT_EVAL_REASONING=none scripts/eval-agent.sh gpt-6-luna`: 10 de los 135 casos; la pasada completa no se repitió ese día |
| API | 82 verificaciones pasaron | `python3 tests/api_smoke.py`, API real local |
| Navegador | 14/14 pasaron en una ejecución completa tras corregir el nombre junto al contador de no leídos | `npm test --prefix frontend`, Chromium escritorio + móvil contra contenedores compilados |
| Adaptador Hospital | pasó | `tests/hospital-client/HospitalClient.Checks.csproj` ejecutado con SDK 10 |
| Bridge Hospital | 36/36 servicio/HTTP-JWT; arquitectura 274/274; contratos 52/52 | validado en copia aislada del hospital antes de publicarse en `main`; revisión independiente sin hallazgos Important nuevos |
| Suite Hospital completa | 3507 aprobadas, 2 fallos conocidos Vitals, 429 omitidas; 3938 total | base origin/main 3893 + 45 pruebas propias (36 bridge y 9 agenda); no se declara toda la suite verde |
| Kapso MCP | conexión y lecturas reales correctas | initialize, tools/list y lectura del número configurado; servidor kapso-mcp 2.0.0 |
| NVIDIA NIM | modelos, tool calling y 2 comprobaciones del asistente pasaron | proveedor real, prompt y contacto sintéticos; modelo `nvidia/nemotron-3-super-120b-a12b` |
| Backup | pasó | dump + keyring generados; dump restaurado en base temporal y consulta sobre campos cifrados |
| Dependencias frontend | 0 vulnerabilidades reportadas | `npm install` / `npm ci` con audit durante el build |
| Formato / secretos | pasó | Prettier, `git diff --check` y escaneo de valores de secretos contra archivos candidatos a commit |

## Qué se comprobó

- Rechazo anónimo, roles de admin/doctor/recepción, tenant autenticado, membresía única incluso ante JWT firmado con empresa contradictoria, escrituras y referencias entre empresas rechazadas.
- Persistencia de contactos, oportunidades, etapas, notas y auditoría; estado conservado tras recargar vistas en navegador.
- Firma HMAC inválida y falsificada; reenvío del mismo webhook y del mismo mensaje con otra clave; eco Business App que pausa al agente; read receipts sobre mensajes existentes; canal pausado impide envío real.
- Agente con conversación humana no invoca NIM; evento antiguo se descarta; takeover humano o desactivación del negocio durante el modelo evita respuesta; envío idempotente y resultado incierto sin reintento; handoff registra historial y acuse.
- Cliente Kapso recupera el customer existente por tenant, o crea con external ID; pruebas sin crear clientes externos reales.
- Agenda privada verifica teléfono y filtra antes de devolver al modelo: no aparecen otros pacientes, sus nombres ni sus identificadores.
- Google usa ID determinista por tenant/cita, PUT→POST en ausencia y DELETE tolerante a evento ausente para los estados reales `cancelled-by-patient`, `cancelled-by-clinic`, `entered-in-error`. El cuerpo excluye datos de paciente.
- Login, bandeja, detalle, notas, contactos, pipeline y configuración en escritorio y móvil; no hay desbordamiento horizontal en las vistas probadas. Capturas locales en `artifacts/` (ignoradas por Git).
- Migración inicial y posterior asociación Kapso aplicadas en base local; cada ejecución backend crea una nueva base temporal y aplica migraciones desde cero.

## Lo que todavía requiere el entorno objetivo

Se validó autenticación de servicio Keycloak y CRUD de agenda contra stores reales del Hospital local sintético. No se ha validado SSO interactivo de producción, Google OAuth real, entrega real de WhatsApp, coexistencia real ni entrega de recetas contra stores reales. El número de Kapso verificado es sandbox sin coexistencia. El bridge Hospital usa fixtures de repositorios y renderer en sus pruebas dirigidas; la suite completa final de Hospital conserva los dos fallos Vitals previamente documentados; no se sustituye la revisión de sus CODEOWNERS.

No se han realizado pruebas de carga, recuperación total de un host perdido, evaluación clínica formal del modelo ni auditoría externa de seguridad. La restauración probada verifica PostgreSQL; la disponibilidad conjunta del keyring y las variables estables debe ensayarse en el entorno de operación. El pipeline GitHub Actions reproduce build, API, backend y navegador con credenciales sintéticas; su estado remoto se consulta en Actions y no se infiere de estos resultados locales.

La entrega es una aplicación ejecutable con verificaciones concretas. Los adaptadores probados y los documentos de despliegue no se presentan como una instalación productiva ya habilitada.

La ejecución remota de `27a8498` detectó ocho fallos al seleccionar a Ana con mensajes sin leer: el contador formaba parte del texto del nombre. El nombre ahora tiene su propio elemento; la prueba de bandeja fuerza el contador en la respuesta de listado para cubrir ese estado también sobre una base local ya leída. La suite local completa pasó después del cambio; las demás llamadas de esa prueba siguen usando la API real.

## Bandeja y CRM: ampliación de atención

- Estados abierta/pendiente/pospuesta/resuelta, prioridad, etiquetas, filtros por canal y responsable, lecturas por usuario y paginación. Asignar a un humano conserva el estado pendiente; habilitar al agente reabre explícitamente.
- Una respuesta entrante reabre la conversación y conserva la atención humana. Las conversaciones pospuestas vencidas se reabren una sola vez, sin enviar mensajes automáticos.
- Ficha CRM compartida por contacto, empresa/convenio, ciclo del cliente, seguimientos vinculados a la conversación y cronología conjunta; referencias a otro paciente o tenant rechazadas.
- Respuestas guardadas por negocio, administradas por supervisores. Insertarlas en el editor no envía un mensaje.
- Dashboard separado y bandeja ajustada a la ventana; las pruebas verifican ausencia de tarjetas de métricas y posición/altura en escritorio y móvil.
- Diagnóstico de canal restringido a administradores; muestra salud del proveedor, webhook y firma sin devolver claves ni encabezados privados.

### Resultado de la búsqueda de números Kapso

Las dos claves facilitadas permiten consultar el mismo proyecto `carsales`. La lista completa accesible contiene únicamente `Sandbox WhatsApp`, ID `597907523413541`; no reporta coexistencia, no tiene webhooks y su comprobación de salud devuelve `unhealthy`. No hay un número operativo verificable con estos accesos. No se enviaron mensajes externos. Se necesita acceso al proyecto de los números reales y la URL HTTPS pública de esta API para completar la prueba de recepción y entrega real.

## Agenda Hospital: alcance actual

Se agregó la consulta por paciente en Hospital (guard/auditoría, filtro tenant/paciente, rango máximo 31 días), y su consumo desde el agente y la ficha de la bandeja. Se corrigió la validación de horarios nocturnos por zona del hospital. Build y pruebas dirigidas pasan; consultar `integrations/hospital/PATIENT-AGENDA.md` para conteos y límites de la evidencia. El 2026-10-03, tras autorización explícita de la cuenta de servicio, se activó la API local adicional y se probó creación, consulta, reprogramación y cancelación real desde CRM, tanto por API como por interfaz. Cada estado se contrastó con la API original Hospital sobre PostgreSQL. El smoke reproducible es `python3 tests/hospital_live.py`; las citas sintéticas terminaron canceladas, preservando el historial.

## Ajuste del contrato de recetas (2026-10-03)

La lectura/PDF recibe únicamente el identificador de receta en la ruta. Hospital resuelve su propietario y valida el teléfono; Recepción verifica también que el propietario devuelto coincide con su contacto antes de pedir el PDF, incluso cuando dos pacientes comparten teléfono. Regresión ejecutada en rojo: `Unexpected Hospital route: /v1/reception/patients/.../prescriptions/.../pdf` (2 fallos); después de actualizar rutas y prevalidar propietario, backend 56/56. El puente de recetas permanece deshabilitado localmente y no se declara validada una entrega clínica real.

## TEL-1 criterio 21 — Kapso devuelve `contacts[].wa_id` (2026-10-25)

Medición autorizada por el dueño (sandbox de Kapso, número de prueba del dueño, sin pacientes). Remitente: el número de `KAPSO_PHONE_NUMBER_ID` (cuenta «Dte Solution»), credenciales leídas por `--env-file` sin imprimirse. Un único envío de la plantilla aprobada `recepcion_cita_una_hora_v1` con valores sintéticos («PRUEBA TÉCNICA TEL-1 c21»), igual que `KapsoClient.SendReminder`. Respuesta literal, con cifras largas enmascaradas:

```
{"messaging_product":"whatsapp","contacts":[{"input":"+503…90","wa_id":"503…90"}],"messages":[{"id":"wamid.…","message_status":"accepted"}]}
HTTP 200
```

Intentos previos en la misma medición: `hello_world` ⇒ 400 `(#131058) Hello World templates can only be sent from the Public Test Numbers`; texto libre ⇒ 422 `Cannot send non-template messages outside the 24-hour window.`

Consecuencia (spec Hospital `telefono-con-codigo-de-pais.spec.md`, criterios 21–22): el envío devuelve el `wa_id`, así que se construye el criterio 22 (guardar el hash del `wa_id` devuelto y casar BAJA/CANCELAR también por él).
