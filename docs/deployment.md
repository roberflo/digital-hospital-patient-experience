# Despliegue y operación

## Servicios en Easypanel

Conectar el repositorio `roberflo/digital-hospital-patient-experience`, rama `main`. Crear los tres servicios siguientes en el mismo proyecto/red privada. No se ha accedido ni desplegado al Easypanel real desde esta tarea.

| Servicio | Construcción / imagen | Puerto interno | Persistencia |
|---|---|---|---|
| db | `postgres:17-alpine` | 5432, privado | `/var/lib/postgresql/data` |
| api | contexto `backend`, Dockerfile `backend/Dockerfile` | 8080 | volumen permanente `/keys`, escribible por UID 1654 |
| web | contexto `frontend`, Dockerfile `frontend/Dockerfile` | 3000 | ninguna |

La ruta de Dockerfile se interpreta respecto al contexto elegido en Easypanel: si el contexto ya es `backend` o `frontend`, usar `Dockerfile`. PostgreSQL y la API no necesitan exponerse directamente al navegador: éste usa el BFF de Next.js. La API sí necesita un dominio HTTPS para el webhook Kapso y callback Google. Restringir el ingreso público de la API a `/webhooks/kapso`, `/webhooks/kapso/general` (número general de la plataforma, si se usa), `/oauth/google/callback` y, si se requiere, health; el tráfico `/api/*` va por red privada desde web. `/platform/reminder-clinics/*` no pasa por el BFF: el operador la llama con su token de `platform-owner` ([appointment-agent.md](appointment-agent.md)), así que se expone sólo si el operador no tiene acceso a la red privada, y nunca otra ruta fuera de `/api`.

Usar una réplica inicial de API. El worker tiene reclamación atómica de jobs y bloqueos PostgreSQL, pero no se ha hecho prueba de carga distribuida. No compartir la base CRM con las tablas de Hospital.

## Variables de producción

Copiar la estructura de `.env.example` al almacén de secretos del despliegue. Generar valores independientes de al menos 32 bytes para `AUTH_SECRET`, `PHONE_HASH_KEY` y contraseña PostgreSQL. No copiar el `.env` de demostración ni publicar las claves en Git.

API:

- `ASPNETCORE_ENVIRONMENT=Production`, `SEND_ENABLED=false` inicialmente.
- `ConnectionStrings__Database=Host=<servicio-db>;Database=recepcion;Username=recepcion;Password=<secreto>`.
- `KEY_DIRECTORY=/keys`, `PHONE_HASH_KEY`, `Auth__Authority`, `Auth__Audience=hospital-api`.
- `DATAPROTECTION_CERT_PATH` y `DATAPROTECTION_CERT_PASSWORD` (MR-37): certificado PKCS#12 que cifra el llavero de `/keys`. **Ningún entorno salvo Development arranca sin `DATAPROTECTION_CERT_PATH`** (`DATAPROTECTION_CERT_PATH is required outside Development`); una contraseña equivocada o un fichero ausente también detienen el arranque nombrando la variable. El certificado se monta fuera de `/keys` y nunca entra en un respaldo. Ver «Llavero protegido».
- `BOOTSTRAP_TENANT_ID`: UUID real de Hospital; `BOOTSTRAP_TENANT_NAME`: nombre del negocio inicial.
- `KAPSO_API_KEY`, `KAPSO_WEBHOOK_SECRET`, opcional `KAPSO_PHONE_NUMBER_ID` para asociar el primer número al tenant bootstrap.
- `NVIDIA_API_KEY`, `AI_BASE_URL=https://integrate.api.nvidia.com/v1`, `AI_MODEL=nvidia/nemotron-3-super-120b-a12b`.
- Opcionales del respaldo Claude: `ANTHROPIC_API_KEY`, `ANTHROPIC_MODEL` (`claude-opus-5-5` por defecto) y `ANTHROPIC_EFFORT` (`low|medium|high|xhigh|max`), que va en la petición como `output_config.effort`; vacía, el esfuerzo por defecto del modelo. No se valida al arrancar: un valor que la API no acepta hace fallar cada llamada a Claude (el paciente recibe el menú).
- Opcionales, en segundos: `AI_TURN_BUDGET_SECONDS` (90 por defecto), lo que el modelo puede tardar en un turno; al agotarse el paciente recibe el menú. Se recorta a 100 (el plazo del turno, 120, menos 20). `AI_ATTEMPT_TIMEOUT_SECONDS` (30 por defecto), lo que puede tardar cada petición al modelo; hay un reintento por proveedor y después el siguiente de la pasarela (OpenAI, luego Claude) si está configurado. Se recorta al timeout del `HttpClient` del agente (90).
- D5: `TEMPLATE_OUTREACH_ENABLED=true` habilita las plantillas de recontacto desde la bandeja (apagada por defecto; ni
  `SEND_ENABLED` ni `REMINDERS_SEND_ENABLED` la sustituyen). Los avisos de cambio de cita necesitan además
  `REMINDERS_SEND_ENABLED=true` y el interruptor por hospital «Avisar cancelaciones y cambios de la clínica»
  (`Tenants.ChangeNoticesEnabled`, apagado). `AGENT_DISCLOSURE=off` sólo existe para pruebas: en producción no se define.
- `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET`, `GOOGLE_REDIRECT_URI=https://<api>/oauth/google/callback`, `FRONTEND_URL=https://<web>`.
- `HOSPITAL_API_URL`, `HOSPITAL_ALLOWED_API_ORIGINS` y `HOSPITAL_PUBLIC_URL`, una vez por instalación (`HOSPITAL_SERVICE_CLIENT_SECRET` solo durante la transición MR-38, ver [hospital-integration.md](hospital-integration.md)) ([hospital-easypanel.md](hospital-easypanel.md)). No hay configuración por hospital.

Web recibe `AUTH_SECRET`, `NEXTAUTH_SECRET` (mismo valor), `NEXTAUTH_URL=https://<web>`, `API_URL=http://<servicio-api>:8080`, `KEYCLOAK_ISSUER`, `KEYCLOAK_CLIENT_ID`, `KEYCLOAK_CLIENT_SECRET` y, opcional, `KEYCLOAK_INTERNAL_ISSUER`. La web no recibe variables de Kapso ni `SEND_ENABLED`/`KAPSO_MANUAL_SEND_ENABLED`: la única bandeja es `/?view=inbox`, servida por la API, que decide cada envío. La vista `/inbox` (Kapso directo) se retiró el 2026-10-25 y redirige a `/?view=inbox` ([inbox.md](inbox.md)). No necesita claves NIM/Google ni acceso a PostgreSQL.

Las migraciones EF están versionadas en `backend/Migrations`. Tras respaldar, iniciar una sola réplica con `INITIALIZE_DATABASE=true` para aplicarlas; después poner `false`. Antes de retroceder una versión, comprobar compatibilidad del esquema; no ejecutar `migrations remove` ni borrar volúmenes en producción.

## Keycloak y hospitales

El realm `hospital` de Hospital es el único proveedor de identidad, en todos los entornos: Recepción no emite tokens, no guarda contraseñas y no tiene usuarios propios. Sus clientes no se crean a mano; los declara y verifica en cada arranque el job `keycloak-config` de Hospital (`infra/keycloak/configure-realms.sh` §9) cuando su `.env` define:

```text
KC_RECEPCION_WEB_CLIENT_SECRET=<secreto>                 # cliente recepcion-web
KC_RECEPCION_WEB_REDIRECT_URIS=https://<web>/api/auth/callback/keycloak
KC_RECEPCION_WEB_WEB_ORIGINS=https://<web>
KC_RECEPCION_SERVICE_CLIENT_SECRET=<secreto>             # clientes recepcion-service-<tenant>
KC_RECEPCION_SERVICE_TENANTS=<uuid> <uuid>               # un hospital por UUID
```

`recepcion-web` es confidencial, authorization code + PKCE, sin acceso directo por contraseña ni cuenta de servicio, y sólo puede afirmar los siete roles de Hospital más `platform-owner`. El access token incluye audiencia `hospital-api`, `sub`, `realm_access.roles` y, salvo para el dueño de plataforma, `tenant_id`.

| Rol en Keycloak (realm `hospital`) | En Recepción | Puede |
|---|---|---|
| `Administrador` | Administrador | Todo lo operativo: equipo, canales, agente, recordatorios, auditoría, cola, respuestas guardadas, macros, reasignación masiva. Sin acceso clínico. |
| `Recepción`, `Admisión` | Recepcionista | Bandeja, contactos, agenda, seguimiento comercial. Transfiere sólo sus conversaciones. |
| `Médicos`, `Odontólogos`, `Nutricionistas` | Doctor | Sus conversaciones asignadas y, con su propia identidad, el expediente del paciente vinculado. |
| `Enfermería` | — | Sin acceso a Recepción. |
| `reception-agent` | — | Capacidad de la cuenta de servicio, nunca de una persona. |
| `platform-owner` (sin `tenant_id`) | Dueño de plataforma | Sólo configurar, en nombre de la recepción que elige: conexión con Hospital y WhatsApp (generar el enlace, sincronizar, pausar un número y habilitarlo si el agente de esa recepción está apagado). Sin bandeja, contactos, pacientes, rutas clínicas, ajustes ni activar el agente. No es miembro de ningún hospital. |

No existen otros roles ni equivalencias: un token sin uno de los seis que dan acceso, y que no sea de plataforma, recibe 403. Los usuarios se materializan al iniciar sesión; un `sub` ya vinculado a un hospital no puede cambiar a otro con un token diferente. Los roles se administran en Keycloak; Recepción sólo permite desactivar el acceso de un miembro.

El espacio de cada hospital lo abre su Administrador al entrar por primera vez (`HOSPITAL_SELF_ONBOARDING=true`) o el operador con `BOOTSTRAP_TENANT_ID` / `BOOTSTRAP_TENANT_NAME`. Cada usuario de hospital pertenece a una sola empresa y no ve selector.

El único selector es el del dueño de plataforma ([platform-owner.md](platform-owner.md)): al entrar elige una recepción de `GET /api/platform/tenants` y la web muestra «Actuando en nombre de ‹recepción›» con «Cambiar». La elección se guarda en la cookie `recepcion.acting` (`__Secure-recepcion.acting` bajo https): HttpOnly, SameSite=Lax, doce horas, cifrada con `AUTH_SECRET` y ligada al `sub` de quien eligió; nunca en `localStorage` ni en la URL. Sólo el proxy del servidor web la convierte en la cabecera `X-Acting-Tenant`, tras validar el id contra la lista leída en servidor; una cabecera enviada por el navegador no se reenvía, y la API la rechaza en un token que no sea de plataforma. Como la cookie es de todo el navegador y no de una pestaña, cada petición de la vista dice qué recepción tiene pintada (`X-Acting-Expected`, que el proxy consume y no reenvía): si no es la sellada, el proxy responde 409 sin llamar a la API y la pestaña deja de operar («Cambió de recepción en otra pestaña»). El dueño no abre el espacio de un hospital: eso sigue siendo del Administrador o de `BOOTSTRAP_TENANT_ID`. No requiere variables nuevas en Recepción; el rol lo emite el job `keycloak-config` de Hospital (`KC_PLATFORM_OWNERS`). Cada acto en nombre queda en `Audit` con la recepción objetivo y el actor `platform:<sub>`. Si a la instalación le falta `KAPSO_API_KEY`, `KAPSO_WEBHOOK_URL` o `KAPSO_WEBHOOK_SECRET`, la vista lo nombra como tarea del operador y no ofrece conectar.

Desplegar el [puente de recetas](../integrations/hospital/README.md) y configurar el `azp` y `sub` reales antes de habilitar entrega clínica. El bot usa `reception-agent` y, para agenda, `Recepción`; nunca necesita un rol médico. La revisión y smoke del bridge con stores reales siguen siendo requisito previo a su habilitación.

## WhatsApp y coexistencia

1. En Configuración → Conectar con Kapso, el administrador genera un cliente Kapso para su empresa o recupera el existente mediante `external_customer_id` igual al UUID del tenant. Una asociación manual previa puede configurarse con `Kapso__Tenants__<UUID>__CustomerId`.
2. Completar Embedded Signup con el negocio; configurar coexistencia para los números elegibles de los doctores. Registrar el identificador verificado, nombre del canal y doctor. El doctor debe haber iniciado sesión y tener rol `doctor`; su identificador es el `sub` compartido con Hospital.
3. Registrar un webhook Kapso dirigido a `https://<api>/webhooks/kapso`. Guardar el secreto de firma correspondiente en `KAPSO_WEBHOOK_SECRET`. Suscribir `whatsapp.message.received`, `whatsapp.message.sent`, `whatsapp.message.delivered`, `whatsapp.message.read`, `whatsapp.message.failed` y `whatsapp.thread.standby`. El receptor usa HMAC SHA256 del body sin modificar, `X-Webhook-Signature`, `X-Webhook-Event` y `X-Idempotency-Key`; acepta entregas individuales o batch.
4. Probar con un teléfono controlado: entrante, respuesta, duplicado de webhook, takeover humano y eco desde Business App. Activar el canal, la guía y el agente; poner `SEND_ENABLED=true` únicamente en ese entorno configurado.

El número suministrado durante el desarrollo se verificó como **sandbox**, `is_coexistence=false`; no representa un número de doctor conectado en coexistencia. No se enviaron mensajes a pacientes durante el desarrollo ni se alteraron webhooks externos existentes. Los mensajes fuera de la ventana de 24 horas deben iniciarse con plantilla aprobada desde Kapso; la UI actual no administra campañas ni plantillas.

## Google Calendar

En Google Cloud, habilitar Calendar API, crear un OAuth client web y registrar el redirect exacto indicado arriba. En Configuración, escribir el ID del calendario compartido del hospital y conectar una cuenta con permisos de escritura. Cada doctor se identifica en el título del evento. Se usa el scope `calendar.events`, refresh token cifrado y estado de un solo uso que expira en diez minutos.

Hospital es la autoridad. El worker sincroniza los próximos 31 días cada 15 minutos; también se puede iniciar la sincronización manual de siete días. Alta y cambios usan una clave estable por tenant/cita; cancelaciones de paciente/hospital y registros por error eliminan el evento. No se envían nombres, teléfonos ni motivos de consulta de pacientes a Google. Editar en Google no cambia Hospital. Si se mueve una cita fuera del horizonte de 31 días, su espejo se actualizará al consultar ese rango; para una conciliación global haría falta ampliar el contrato de cambios de Hospital.

## NIM y alcance del agente

El proveedor está encapsulado tras la API de Chat Completions compatible con OpenAI. Para migrarlo, cambiar URL/modelo/credencial y ejecutar las pruebas de herramientas del nuevo proveedor; El agente de WhatsApp corre sobre Microsoft Agent Framework con el cliente compatible con OpenAI: una pasarela NIM → OpenAI → Claude: entra cada proveedor configurado (`NVIDIA_API_KEY`; `OPENAI_API_KEY` y `OPENAI_MODEL`; `ANTHROPIC_API_KEY` y opcional `ANTHROPIC_MODEL`, por defecto `claude-opus-5-5`, por el SDK oficial `Anthropic`) y una llamada fallida se repite en el siguiente. Basta uno. Las evals de un proveedor solo: `AGENT_EVAL_PROVIDER=openai|claude scripts/eval-agent.sh [modelo]`. El modelo NIM se elige con `scripts/eval-agent.sh <modelo>`; el elegido es `nvidia/nemotron-3-super-120b-a12b` ([resultados](reception-agent.md)). El agente ya no envía `chat_template_kwargs`; el asistente interno sí.

El agente de WhatsApp envía al proveedor la guía de atención, hasta 24 mensajes del hilo y resultados de herramientas de ese paciente, incluidas instrucciones de recetas cuando se solicitan. La aplicación comprueba identidad y permisos antes de entregarlos. El asistente interno utiliza sólo contadores anónimos y la pregunta escrita por el usuario; el ID del contacto seleccionado no se incluye en el prompt. Ningún modelo puede cambiar tenant o URL de Hospital.

## Operación y respaldo

- Observabilidad: `OTEL_EXPORTER_OTLP_ENDPOINT` (y `OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf` para el puerto 4318) en `recepcion-api` y `web` envía trazas y métricas a un colector **propio**; sin ella no se exporta nada. Un turno del agente es la traza `agent.turn` y continúa dentro de Hospital. Nunca un SaaS sin fila de sub-procesador (Hospital `docs/features/21-observabilidad/opentelemetry.spec.md`).

- Comprobar `/health/live`, `/health/ready` y el inicio de sesión después de cada despliegue. `/health/ready` responde 503 si falta aplicar alguna migración (p. ej., se olvidó `INITIALIZE_DATABASE=true`), así que un despliegue a medias no aparece sano.
- Monitor externo de disponibilidad (cualquiera que avise por correo o mensaje) sobre `https://<api>/health/ready` y la página de inicio de web, cada minuto. Sin él, nadie se entera de una caída fuera de horario. Un segundo monitor sobre `https://<api>/health/attention`: responde 503 mientras, en los últimos 30 minutos, algún turno del agente falló o se abandonó, o un envío o recordatorio quedó incierto (sólo cuentas, sin hospital ni paciente). Quien recibe el aviso revisa `/api/jobs` como Administrador. Exponer sólo al monitor, como health.
- Revisar `/api/jobs` y `/api/audit` como Administrador; `failed` o `uncertain` requieren seguimiento humano. Una entrega incierta conserva el intento y no se reenvía automáticamente: consultar WhatsApp/agenda antes de repetir.
- **Antes del primer paciente, respaldo programado y una restauración ensayada.** En Easypanel, un cron del host (o del panel) ejecuta `scripts/backup.sh` cada noche con `BACKUP_DB_EXEC="docker exec -i <contenedor-db>"` y `BACKUP_API_EXEC="docker exec -i <contenedor-api>"` (`docker ps` da los nombres); sin esas variables usa Compose. Después del script, copiar cada destino a su almacén fuera del host (p. ej. `rclone copy` a dos buckets distintos) y comprobar que el cron avisa si falla. Registrar aquí la fecha del último ensayo de restauración. Usar `scripts/backup.sh` con Compose o el equivalente en Easypanel. Exige `BACKUP_DB_DIR` y `BACKUP_KEYRING_DIR` distintos (ninguno dentro del otro) y `KEYRING_BACKUP_PASSPHRASE`. El dump de PostgreSQL va a `BACKUP_DB_DIR`; `/keys` va a `BACKUP_KEYRING_DIR` como `keyring-<fecha>.tar.gz.enc`, cifrado con `openssl enc -aes-256-cbc -pbkdf2 -iter 600000`, y el script lo descifra y lista antes de darlo por bueno. Llevar cada destino a un almacén fuera del host distinto; la frase de paso se guarda aparte de ambos, nunca junto al dump.
- Restauración: detener API, restaurar el dump con `pg_restore` en una base vacía, descifrar y restaurar `/keys` (abajo) con dueño UID 1654, montar el **mismo** certificado del llavero, conservar el mismo `PHONE_HASH_KEY`, y reiniciar la API de una versión compatible. Nunca restaurar sobre datos activos sin respaldo y ventana de mantenimiento.

### Llavero protegido (MR-37)

Autorizado por el dueño el 2026-10-17.

Con `DATAPROTECTION_CERT_PATH` cada clave nueva de DataProtection se escribe en `/keys` cifrada con el certificado (`<encryptedSecret>` con `EncryptedKey`). Al arrancar, si la clave que DataProtection usaría por defecto no está cifrada (o no hay ninguna), la API crea una clave nueva cifrada (vigencia 90 días) que pasa a ser la de uso, y revoca las claves sin cifrar programadas para activarse más adelante (aún no protegieron nada); las claves viejas sin cifrar **siguen leyéndose**. Límite: lo cifrado con una clave vieja sigue legible con solo `/keys` mientras exista; deja de depender de ella cuando ese dato se reescribe. Development sin certificado funciona como antes.

- **Volver a una versión anterior a MR-37 deja ilegible lo escrito desde el despliegue**: esa versión no carga el certificado y no puede descifrar las claves nuevas. Si hubo que volver atrás y ya escribió con una clave suya sin cifrar, el siguiente arranque con MR-37 lo detecta y vuelve a una clave cifrada; lo escrito durante el retroceso queda con esa clave sin cifrar.
- **Custodia**: perder el `.p12` o su contraseña deja ilegible todo lo escrito desde MR-37, aunque `/keys` y el dump estén intactos. Guardar ambos en el gestor de secretos, en un lugar distinto de los respaldos.
- **Rotación del certificado: aún no se soporta.** Cambiar el certificado montado deja ilegibles las claves cifradas con el anterior. Soportarlo exige cargar también el anterior con `UnprotectKeysWithAnyCertificate` y crear una clave nueva con el nuevo; queda para un cambio aparte.

**Paso de despliegue, antes de desplegar la versión con MR-37:**

1. Generar el certificado fuera del repositorio (RSA 3072, PKCS#12 con contraseña). En local: `DATAPROTECTION_CERT_PASSWORD=… scripts/dev-keyring-cert.sh` lo escribe en `${HOME}/.config/recepcion/dataprotection.p12` y se niega a sobrescribirlo. `*.p12` y `*.pfx` están en `.gitignore`.
2. En Easypanel, en la API de Recepción: Easypanel monta ficheros como texto, así que se pega el **base64** del `.p12` (`base64 -i dataprotection.p12` en macOS, `base64 -w 76 dataprotection.p12` en Linux): Mounts → File, ruta `/run/secrets/dataprotection.p12.b64`, **fuera** del volumen `/keys`. La API acepta el `.p12` binario o su base64 en la misma variable, sin otra configuración. Definir `DATAPROTECTION_CERT_PATH=/run/secrets/dataprotection.p12.b64` y `DATAPROTECTION_CERT_PASSWORD`. Guardar una copia del `.p12` y su contraseña en el gestor de secretos, separada de los respaldos.
3. Desplegar. Si falta el certificado, la API no arranca y el log dice qué variable falta: es el comportamiento buscado, no un fallo a reintentar.
4. Comprobar `/health/ready` y que en `/keys` apareció un `key-*.xml` que contiene `encryptedSecret`.

En Compose local: `DATAPROTECTION_CERT_FILE=<ruta del .p12 en el host>` y `DATAPROTECTION_CERT_PASSWORD` en el entorno, y `docker compose -f docker-compose.yml -f docker-compose.keyring.yml up -d`. No poner `DATAPROTECTION_CERT_PATH` en `.env`: la API lo recibiría sin el fichero montado.

**Permisos del fichero**: la API corre como UID 1654. En Linux un bind mount conserva dueño y modo del host, y un `.p12` con `0600` de otro usuario no se puede leer: la API se detiene con `DATAPROTECTION_CERT_PATH is not readable by the API user (UID 1654)`. Usar `sudo chown 1654 dataprotection.p12 && chmod 0400 dataprotection.p12` (o un grupo compartido con `0440`). En Docker Desktop (macOS) no hace falta.

Las variables del llavero y de `backup.sh` no están en `.env.example`: ese fichero lo protege un hook frente a los agentes que implementaron MR-37. Esta sección es su referencia.

**Ensayo de restauración** (en un entorno separado, nunca sobre la base compartida):

```sh
mkdir restored-keys
openssl enc -d -aes-256-cbc -pbkdf2 -iter 600000 -pass env:KEYRING_BACKUP_PASSPHRASE \
  -in keyring-<fecha>.tar.gz.enc | tar -xzf - -C restored-keys
grep -l encryptedSecret restored-keys/*.xml   # claves protegidas por el certificado
```

1. Con certificado: restaurar dump y `restored-keys` en el entorno de ensayo, montar el certificado y arrancar; abrir una conversación con mensajes y un contacto: se leen.
2. Sin certificado (caso que debe fallar): el mismo arranque en Production se detiene con `DATAPROTECTION_CERT_PATH is required outside Development`. Con Development, las claves cifradas no se pueden descifrar y los datos protegidos con ellas no se leen; los protegidos con claves viejas sin cifrar sí. Esto demuestra que `/keys` solo ya no basta.
3. Con una frase de paso equivocada `openssl` responde `bad decrypt` y no extrae nada.

Ejecutado el 2026-10-17 en local con datos sintéticos, en proyectos de Compose desechables (`kd-a`, `kd-b`: Postgres 17 propio, red propia, API construida desde el árbol de MR-37 en Production, `SEND_ENABLED=false`, sin claves de Kapso ni de modelo) y un sondeo que lee y escribe un contacto mediante `Hosting.AddRecepcionServices`:

| Paso | Resultado |
|---|---|
| A: contacto «old» escrito sin certificado | 1 clave, `encryptedSecret=0` |
| A: API con certificado | `/health/ready` 200; clave nueva cifrada creada al arrancar |
| A: contacto «new» con certificado; `backup.sh` (con `COMPOSE_PROJECT_NAME`/`COMPOSE_FILE`) | dump y `keyring-*.tar.gz.enc` en destinos separados (`openssl enc'd data with salted password`) |
| B: `pg_restore` en Postgres vacío + llavero descifrado en directorio vacío | `/keys` idéntico (`diff -r`); API con el certificado **en base64**: `/health/ready` 200 |
| B: lectura con certificado | «old» y «new» legibles |
| C: API sin certificado | `Unhandled exception. System.InvalidOperationException: DATAPROTECTION_CERT_PATH is required outside Development`; `/health/ready` sin respuesta |
| C: lectura sin certificado | «old» legible; «new» **no legible** (`CryptographicException`) |
| Frase de paso equivocada | `bad decrypt`, nada extraído |

Antes, con un `docker` simulado: rechazo de destinos iguales o anidados, de la frase ausente y de un llavero vacío.

- Perder `/keys` impide descifrar contactos/mensajes/notas/tokens. Cambiar `PHONE_HASH_KEY` exige recalcular los índices de teléfonos; no cambiarlo como si fuera una contraseña ordinaria.
- Logs operativos omiten cuerpos de mensajes y errores detallados de proveedores. Proteger también los volúmenes, copias de seguridad, acceso al host y retención de datos.

## Aceptación antes de pacientes reales

Completar login/renovación con Keycloak real, dos empresas reales aisladas, agenda y bridge clínico con stores reales, PDF de receta firmada, Google OAuth con una cuenta de prueba, coexistencia de un número elegible y prueba controlada de envío/recepción. Validar los horarios de médicos y el flujo operativo con personal del hospital. La agenda Hospital permite solapamientos de forma intencional: el CRM vuelve a consultar disponibilidad y deriva conflictos, pero no puede garantizar bloqueo atómico de slots que Hospital aún no ofrece.

## Conexión con el Hospital existente

Usar [hospital-easypanel.md](hospital-easypanel.md) para configurar el acceso compartido una sola vez. Cada hospital queda conectado cuando su Administrador inicia sesión con su cuenta de Hospital: la identidad firmada decide el hospital y **Mi hospital** sólo comprueba la agenda (`POST /api/hospital/connection/check`), sin escribir URLs, identificadores ni secretos. El alta automática de espacios requiere `HOSPITAL_SELF_ONBOARDING=true` y un Administrador autenticado por Hospital.

`PUT /api/hospital/connection` (Administrador o dueño de plataforma) sigue existiendo sin interfaz: valida credenciales y tenant contra Hospital antes de guardar una conexión cifrada por hospital, que reemplaza a los valores de instalación. Lo usan `tests/hospital_connection_live.cjs` (comprueba que un destino no permitido se rechaza sin reemplazar la conexión válida) y la matriz de rutas del dueño de plataforma (`PlatformOwnerTests`, `docs/platform-owner.plan.md` REC-2); no se retira mientras ellos la midan.

## Despliegue de la ronda 2026-10

Lo que el operador hace al desplegar la versión con MR-1…MR-44 ([mejoras-revision-2026-10.md](mejoras-revision-2026-10.md)). En este orden:

**Antes**

1. **Hospital primero.** Ejecutar el paso `--migrate` de Hospital (crea `appointment_creation_key` y `registration_key`, las tablas de `Idempotency-Key`) y desplegar Hospital con la lectura `GET v1/agenda/patients/{id}/earlier` (MR-42) y `Idempotency-Key` en `POST v1/agenda` y `POST v1/patients` (MR-41), con la regla de MR-43 en `earlier` (primera vez = sin citas anteriores a las que el paciente llegó) y la lectura `GET v1/agenda/patients/{id}/attendance` (MR-44); ambas en Hospital `mr/hosp-43`. Con un Hospital anterior Recepción no falla, pero toda cita sale `follow-up` (la lectura da 404), con uno sin MR-43 la regla sigue siendo «cualquier cita no cancelada», y sin `attendance` el perfil del contacto no muestra los no-show. Recepción ya envía `Idempotency-Key`, y tras un timeout en la creación de cita del personal libera el recibo para que repetir con la misma clave llegue a Hospital, que devuelve la cita original. **Ese reintento solo es seguro con un Hospital que tenga MR-41**: uno anterior ignora la cabecera y la repetición crearía una segunda cita. Por eso Hospital va antes, sin excepción.
2. **Certificado del llavero (MR-37).** Generarlo, montarlo fuera de `/keys` y definir `DATAPROTECTION_CERT_PATH` y `DATAPROTECTION_CERT_PASSWORD` según «Llavero protegido» (arriba). Sin él la API no arranca fuera de Development: es lo buscado. Guardar el `.p12` y su contraseña en el gestor de secretos, aparte de los respaldos.
3. **Respaldo.** `scripts/backup.sh` antes de migrar (dump y llavero en destinos separados).
4. **`AGENT_LEGACY_QUESTIONS_BEFORE` (MR-40)** con la hora real del despliegue en ISO-8601 con zona (`2026-10-18T09:00:00-06:00`). Un «sí» a una pregunta que la versión anterior envió antes de esa hora se sigue entendiendo durante 24 h; sin la variable el corte es `2026-10-18T01:30Z`, y las preguntas enviadas entre ese corte y el despliegue real se quedarían sin respuesta reconocida. Ante la duda, mejor equivocarse hacia **tarde** (unos minutos después de que arranque la versión nueva): la transición sólo lee preguntas sin `PendingAction`, que la versión nueva siempre registra, y caduca a las 24 h; hacia temprano, un «sí» a una pregunta de la versión vieja deja de entenderse. Un valor ilegible o sin zona detiene el arranque (`AGENT_LEGACY_QUESTIONS_BEFORE must be an ISO-8601 time with its zone`). Se retira después del 2026-11-17.
5. Opcionales: `AI_TURN_BUDGET_SECONDS` (90) y `AI_ATTEMPT_TIMEOUT_SECONDS` (30), ver «Variables de producción». Sin definirlas rigen los valores por defecto.

**Al desplegar**

6. **Migraciones `JobsStatusIndex` (MR-39) y `PendingActions` (MR-40).** Se aplican al arrancar una réplica con `INITIALIZE_DATABASE=true`; después volver a `false`. `PendingActions` borra una sola vez las filas de estado de `Activity` (`intake`, `visit_kind`, `proposal:%`); `proposal_used:%` y el historial se quedan. Una propuesta sin confirmar o un registro a medias en ese momento se pierden: el paciente vuelve a pedir la cita.
   **Si se olvida `INITIALIZE_DATABASE=true`** la API arranca pero `/health/ready` responde 503 (comprueba conexión **y** migraciones pendientes, `Program.cs`); si se ignora, cada turno del agente termina `failed` con `42P01` (no existe la relación `PendingActions`) y, con la ventana de WhatsApp abierta, el paciente recibe el aviso de turno fallido (MR-3). Por eso el paso 7 mira la tabla de migraciones, no la salud.

**Después**

7. `/health/ready` y el inicio de sesión; en `/keys` aparece un `key-*.xml` con `encryptedSecret`. Y las dos migraciones aplicadas (en Compose; en Easypanel, la misma consulta en la consola del servicio db):

   ```sh
   docker compose exec -T db psql -U recepcion -d recepcion -c \
     "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" IN ('20261017201035_JobsStatusIndex','20261017235936_PendingActions');"
   ```

   Deben salir las dos filas; con una sola o ninguna, repetir el paso 6.
8. En `/api/jobs`, que no queden trabajos `failed` nuevos; una cita de prueba con un paciente sintético sale `first-visit` o `follow-up` según su historial en Hospital.

**Retroceder**

- Tras MR-37 una imagen anterior **no puede leer lo cifrado desde el despliegue**: no carga el certificado y las claves nuevas del llavero están cifradas con él (ver «Llavero protegido»). Retroceder la imagen sin restaurar deja ilegibles los contactos, mensajes y tokens escritos desde entonces.
- El `Down` de `PendingActions` sólo borra la tabla: **no recupera las filas de `Activity` que la migración borró** (`intake`, `visit_kind`, `proposal:%`). La única vuelta atrás completa es restaurar el dump y el llavero del paso 3.

## Despliegue de D5 (recontacto, avisos de cambio y agenda por servicio)

1. **Hospital primero**, con HD5 (`noticeState` en la cita del paciente, `Idempotency-Key` en `service-bookings` y
   `resource-bookings`). Un Hospital anterior acepta esas rutas pero tira la clave: no hay forma de detectarlo en ejecución, así que
   Recepción con SRV no se despliega antes.
2. Migración `20261209050452_D5AppointmentNotices` (co-firmada por el dueño el 2026-12-08): `Tenants.ChangeNoticesEnabled`,
   `AppointmentBaselines` y `AppointmentNotices` con su índice único. Sin PHI nueva. Respaldar y aplicar como las demás.
3. Subir a la WABA de cada clínica las cinco plantillas de `integrations/kapso/templates/` (`seguimiento_v1`,
   `presupuesto_listo_v1`, `cita_novedad_v1`, `cita_cancelada_v1`, `cita_movida_v1`) y esperar `APPROVED` (OQ-D5-1). Mientras no lo
   estén, la bandeja las muestra «Pendiente en Meta» y los avisos quedan pendientes con «Plantilla pendiente de aprobación».
4. Encender (`TEMPLATE_OUTREACH_ENABLED`, `ChangeNoticesEnabled`) sólo tras OQ-D5-1 (Meta) y OQ-D5-3 (contratos con Kapso y Meta).
