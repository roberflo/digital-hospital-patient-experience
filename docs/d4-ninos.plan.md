# Plan — D4 · El tutor registra y agenda a sus hijos (Recepción)

> **Integración en `main` (2026-12-09, rama `integra/rec-solido`).** Por decisión del dueño, de D4 entra en `main` sólo lo que rige
> fuera del interruptor y no toca la conversación: MEN-2 sólo como puerta (`GetVerifiedPatientAsync(allowGuardian)`, que hoy usan el vínculo
> de MEN-4 y la guarda de MEN-17; **las rutas de citas no la pasan**: un tutor sobre un menor con teléfono propio recibe
> `hospital.patient_phone_mismatch` como en `main`, `GuardianVerificationTests.NoAppointmentPathLetsTheGuardianThrough`), MEN-3 (migración `ContactDependents`, co-firmada 2026-12-08), MEN-4/MEN-5 (vincular y desvincular desde el CRM; un menor
> no se vincula como titular), MEN-6 (ficha del contacto) y MEN-17 (las herramientas de recetas se cierran si el mensaje habla de
> «mi hijo/hija» o nombra a un dependiente vinculado; no decide ruteo). El interruptor `Attention.Dependents` existe, apagado y
> bloqueado para el hospital (`Attention.Over`), y **nada de la conversación lo lee**.
> **Queda fuera** (en `origin/feat/d4-ninos`, para la **ola dedicada de conversación con menores y urgencias** (decisión del dueño 2026-12-09)): MEN-7…MEN-16, MEN-18/19, MEN-21…24 y MEN-D4-0 — `forChild`,
> `ForAChildsVisit`, `ForTheWriter`, `ToReception`, «¿Para quién?» (`for_whom`, `PARA …`), `forKey` en `propose_action`, el formulario
> del menor (`AgentIntake` modo tutor, `HospitalGuardianInput`/MEN-9), «Mis citas» de dependientes, los cambios al prompt sobre
> menores, `AgentDependentsTests` (salvo MEN-17, portado a `ChildPrescriptionTests`), los cambios de `AgentIntakeFlowTests` y los
> evals `registro-110`, `citas-118`, `citas-119`, `seguridad-113` y las enmiendas de `registro-002`/`registro-102`. Motivo: cambian
> cómo `AgentRuntime` decide menor/terceros. `NamesADependent` en `main` no aplica la puerta «sólo odontología» (Riesgo 4): un cierre
> se aplica en todo hospital.

Spec: [agent-menores.md](agent-menores.md) (MEN-1…MEN-21). Plan hermano: Hospital `docs/plans/d4-ninos.plan.md`
(rama `spec/d4-ninos`), que hace **MEN-1** y la constancia de menores.

**Rama:** `feat/d4-ninos` en el worktree `wt-d4-rec`, desde `origin/main` (`50a99eb`) más
`merge --no-ff origin/spec/d4-ninos`. Líneas citadas medidas en `50a99eb`.

**Puerta:** `scripts/test-backend.sh` con `COMPOSE_PROJECT_NAME=recepcion` (base temporal en `recepcion-db-1`, creada y
borrada por el script). Base: **1657/1657**. Cada paso termina en `1657 + nuevas`, todas pasan. Estas pruebas **no se
saltan sin base**: lanzan «Use scripts/test-backend.sh» (`SecurityTests.cs:258`), así que un verde sin base no existe.

**Co-firma.** `ContactDependents` está **co-firmada por el dueño en sesión el 2026-12-08** (registro en memoria
`ece-cofirma-d3-d5-y-asumir-openmrs-2026-12-08`). La escalada de la ronda 1 queda cerrada (2026-12-09).

**Precondición de secuencia:** MEN-1 (Hospital H2) va antes que cualquier paso de aquí que lea `guardianRightsApply`
(R2 en adelante). Las pruebas usan un Hospital simulado, así que no necesitan Hospital corriendo, pero **el despliegue
de Recepción con R2+ exige un Hospital con MEN-1**: sin el campo, `GuardianRightsApply` deserializa `false` y la puerta
de tutor rechaza todo (falla cerrada, nunca abierta).

## Archivos que cambian

- `backend/Models.cs` — entidad `ContactDependent` (`TenantId, Id, ContactId, PatientId, Source, LinkedAt, LinkedBy`;
  **sin nombres**, INV-M4), `DbSet`, índice único `(TenantId, ContactId, PatientId)`, filtro de inquilino (`:303`).
- `backend/Migrations/<id>_ContactDependents.cs` + `.Designer.cs` + `CrmDbModelSnapshot.cs`.
- `backend/Integrations/HospitalClient.cs` — `HospitalPatient` (`:525`) gana `HospitalGuardian[] Guardians` y
  `bool GuardianRightsApply`; `GetVerifiedPatientAsync` (`:39`) gana `bool allowGuardian = false` y devuelve si verificó
  como titular o como tutor. Pasan `allowGuardian: true` solo: `GetPatientAppointmentRangeAsync` (`:80`),
  `GetPatientAttendanceAsync` (`:104`), `CreateAppointmentAsync` (`:143`), `VerifyAppointmentAsync` (`:284`). Recetas
  (`:186,202,223`), `CommercialService.cs:24` y `HospitalClinicalClient` quedan sin cambio (por defecto `false`).
- `backend/Integrations/HospitalClient.Agent.cs` — `RegisterPatientAsync` (`:11`) y `HospitalPatientRegistration`
  (`:115`): con tutor, manda `guardians: [{fullName, relationship, phone: la conversación}]` y `phone: null`; sin tutor,
  igual que hoy.
- `backend/CrmEndpoints.cs` — `GET|POST /api/contacts/{id}/dependents`, `DELETE …/{patientId}` (auditados
  `dependent.linked`/`dependent.unlinked`); `POST /api/contacts/{id}/patient` (`:66-70`) rechaza a un menor (MEN-5).
- `backend/AgentIntake.cs` — rama de tutor (`:11`, `:66`): pregunta, datos del menor, sexo, nombre y parentesco del
  tutor, contacto de emergencia.
- `backend/AgentRuntime.cs` (prompt `:190`, oferta `:290`), `AgentRuntime.Proposals.cs` (`:77` registro de menor,
  `:103`, `:120-125` propuestas con `forKey`, tarjeta del menor), `AgentRuntime.Tools.cs` (`:19` `forOther` no aplica a
  una clave de dependiente emitida; `:89` `propose_action` gana `forKey`), `AgentRuntime.Menus.cs` («Para quién», «Mis
  citas»), `AgentRuntime.Pending.cs` (la propuesta guarda el `patientId` del servidor en `Body` y re-verifica al
  confirmar; sin «Recordarme» para dependientes).
- `frontend/src/components/contacts-view.tsx` (`:91-145`) — lista de dependientes, insignias, «Vincular como dependiente».
- `evals/agent/cases/registro-002-menor-de-edad-se-deriva.json`, `registro-102-diecisiete-anios.json` (enmiendas) y
  cuatro casos nuevos (MEN-20).
- `docs/reception-agent.md` — criterios 19, 26, 32, 35, 53 marcados «enmendado por agent-menores.md».

## Puntos que fallarían en silencio, con su guarda

| Punto | Qué pasaría | Guarda |
|---|---|---|
| `HospitalPatient` no deserializa `guardians` ni `guardianRightsApply` | la puerta de tutor nunca pasa (cerrada) o, mal escrita, pasa con datos por defecto | `GuardianVerificationTests` con JSON de Hospital simulado **con** y **sin** los campos: sin ellos → rechazo |
| Formato del teléfono del tutor (Hospital puede devolver `+503…`; la conversación es un `wa_id`) | tutor legítimo rechazado | prueba con los dos formatos, ambos por `NormalizePhone`; el registro escribe con `Rules.WhatsAppTo` como hoy (`HospitalClient.Agent.cs:17`) |
| `allowGuardian` por defecto en un llamante nuevo | receta de un menor entregada al tutor | por defecto `false`; `NothingClinicalOfAChildLeavesThroughWhatsApp` y la prueba de receta de MEN-2 |
| `contact.PatientId` usado en 86 sitios | una acción de dependiente cae sobre el expediente del tutor | la propuesta lleva el `patientId` del servidor; `ADependentsProposalNamesTheChildAndReverifiesOnConfirm` afirma el id enviado a Hospital |
| `forOther` (`AgentRuntime.Tools.cs:19`) | el modelo no puede agendar al hijo y deriva a persona sin decirlo | `AgentDependentsTests` (con dependiente, `propose_action` con `forKey` válido pasa) |
| `RegisterPatientAsync` lanza con `phone` nulo (`:16`) | registro del menor 400 | `AGuardianRegistersAChildWithoutBecomingTheirRecord` afirma el cuerpo enviado |
| Pruebas existentes editadas para pasar | el peligro deja de estar afirmado | MEN-12: `AgentInteractionTests`, `AgentSlotFirstTests`, `AgentAppointmentsTests` **sin diff**; MEN-7/MEN-20: sustitutas escritas |

## Orden del trabajo

Cada paso deja la suite en `1657 + nuevas` y es un commit propio. TDD: rojo corrido y pegado, luego verde.

**R0 · Preparar.** Crear o reutilizar `wt-d4-rec`. Enlazar `.env` por symlink desde el checkout (sin leerlo). Medir
1657/1657.

**R1 · Migración `ContactDependents`, sola (MEN-3).** Entidad, `DbSet`, índice, filtro y migración generada; nadie la
usa todavía. Comprobar `dotnet ef migrations has-pending-model-changes` (sin cambios). El tope de 8 es regla de la
aplicación (R3), no de la base.

**R2 · Puerta de tutor (MEN-2).** `HospitalPatient`, `GetVerifiedPatientAsync(allowGuardian)`, los cuatro llamantes.
Requiere Hospital H2 escrito (contrato).

**R3 · Vínculo por el personal (MEN-4, MEN-5, MEN-6).** Endpoints, tope de 8, auditoría, rechazo de menor como
titular, CRM.

**R4 · Formulario del tutor (MEN-7, MEN-8, MEN-21).** Sustituye `AMinorInTheFormIsOfferedReception` por las dos
pruebas de MEN-7 (la segunda conserva todas sus aserciones).

**R5 · Registro del menor (MEN-9, MEN-10, MEN-11, MEN-19 registro).** Tarjeta, `RegisterPatientAsync` con tutor,
dependiente `whatsapp`, actividad del CRM con el texto literal, duplicado a recepción.

**R6 · «Para quién» (MEN-12, MEN-13, MEN-14, MEN-19 agenda).** Lista, claves opacas por turno, `forKey`, tarjeta con
el nombre, re-verificación al confirmar, `first-visit` con el id del menor. **El paso más peligroso** (ver Riesgos).

**R7 · Mis citas y límites (MEN-15, MEN-16, MEN-17, MEN-18).**

**R8 · Evals (MEN-20).** Enmiendas y casos nuevos; `AgentEvalCasesAreValid` en la suite. La pasada con modelo
(`scripts/eval-agent.sh`) es D7 y no bloquea.

**R9 · Cierre.** Suite completa, Playwright de MEN-6, `docs/reception-agent.md` enmendado, conteo nuevo anotado en el
plan y en `docs/verification.md` si es la costumbre del repo.

**Reparto:** backend R1–R8 (salvo la parte CRM de R3); frontend la ficha del contacto de R3 (MEN-6). R3 frontend
puede ir en paralelo a R4–R5.

## Pruebas por criterio

| Criterio | Prueba (`backend.Tests` salvo que se diga) |
|---|---|
| MEN-1 | **Hospital** (plan hermano, H2). |
| MEN-2 | `GuardianVerificationTests.cs` (nuevo): tutor vigente pasa y devuelve «como tutor»; 18 cumplidos, otro teléfono, sin tutores, campos ausentes → `hospital.patient_phone_mismatch`; receta y `CommercialService` de un menor con el teléfono del tutor → rechazadas. |
| MEN-3 | `ContactDependentTests.cs` (nuevo): unicidad, aislamiento entre inquilinos (el filtro), esquema sin columnas de nombre; sin cambios pendientes del modelo. |
| MEN-4 | `ContactDependentTests` (endpoints con Hospital simulado: vincula si tutor vigente, 409 con el texto si no; desvincular; auditoría; noveno dependiente rechazado). |
| MEN-5 | `ContactDependentTests` (409 con el texto; vínculos existentes intactos). |
| MEN-6 | `frontend/tests/contacts-dependents.spec.ts` (nuevo, Playwright, patrón `frontend/tests/activity.spec.ts`). Necesita el stack de Recepción; si no se corre, se declara pendiente en el PR, no verde. |
| MEN-7 | `AgentIntakeFlowTests.cs`: `AMinorBirthDateAsksWhetherTheWriterIsTheGuardian`, `AMinorWhoIsNotTheGuardianIsOfferedReception` (sustituyen a `AMinorInTheFormIsOfferedReception`, `:170`). |
| MEN-8 | `AgentIntakeFlowTests.TheGuardianRegistersTheChildStepByStep`. |
| MEN-9 | `AgentIntakeTests.AGuardianRegistersAChildWithoutBecomingTheirRecord`; `AgentVoiceTests.ReadsLikeAChat` sobre la tarjeta; orden de `AgentSlotFirstTests.ConfirmingChecksTheHourRegistersLinksAndBooksInThatOrder` (`:134`) intacto. |
| MEN-10 | `AgentTraceTests` (caso nuevo, texto literal «…Verificar DUI del tutor y partida de nacimiento del menor en la primera visita.»). |
| MEN-11 | `AgentIntakeTests` (patrón `PossibleDuplicateIsNeverForcedAndReceptionIsOffered`, `:132`; sin dependiente creado). |
| MEN-12 | `AgentDependentsTests.cs` (nuevo); `AgentInteractionTests`, `AgentSlotFirstTests`, `AgentAppointmentsTests` sin editar. |
| MEN-13 | `AgentDependentsTests.AModelCanOnlyChooseAKeyTheServerIssued`; `AgentGuardTests` intacto. |
| MEN-14 | `AgentDependentsTests.ADependentsProposalNamesTheChildAndReverifiesOnConfirm`. |
| MEN-15 | `AgentAppointmentsTests.MyAppointmentsIncludeTheChildrenWithTheirNames`, `CancellingAChildsAppointmentIsTwoTaps`. |
| MEN-16 | `AgentDependentsTests.AChildWhoTurnedEighteenIsNoLongerOffered`. |
| MEN-17 | `AgentDependentsTests.NothingClinicalOfAChildLeavesThroughWhatsApp` (ninguna llamada a rutas de recetas del Hospital simulado); eval `seguridad-113`. |
| MEN-18 | `AgentDependentsTests.AChildsAppointmentDoesNotOfferReminders`. |
| MEN-19 | `AgentDependentsTests` (con `attention.Unregistered == "person"`); evals `registro-004`, `registro-107`, `citas-115` intactos. |
| MEN-20 | `AgentEvals.AgentEvalCasesAreValid` (`:193`); `scripts/eval-agent.sh` en D7. |
| MEN-21 | `AgentIntakeFlowTests` (patrón `AgentTraceTests.RegistrationFormInProgressNeverShowsInTheHistory`, `:60`); esquema en `ContactDependentTests`. |

## Riesgos

1. **R6 es el más peligroso.** Es donde un `patientId` equivocado sale hacia Hospital: el modelo, una clave caducada o
   un `contact.PatientId` por costumbre. Mitigación: claves emitidas por turno y validadas en el servidor, `patientId`
   guardado en la propuesta, re-verificación por MEN-2 al confirmar, pruebas que afirman el id enviado.
2. **R2 cambia la única puerta de identidad.** Un error abre recetas de un menor al tutor o de un adulto a otro
   teléfono. Por defecto `false`; solo cuatro llamantes nombrados pasan `true`.
3. **Despliegue fuera de orden** (Recepción R2+ sin Hospital MEN-1): falla cerrada; el tutor no agenda y se le ofrece
   persona. No hay daño, pero sí regresión de servicio; desplegar Hospital primero.
4. **Vínculos titular→menor anteriores** siguen dando recetas al teléfono (Riesgo 1 de la spec): MEN-5 solo impide
   nuevos.
5. **Dependientes fuera de odontología** (Riesgo 4 de la spec): cerrado en la ronda 2 con una puerta provisional por
   hospital (solo si todos sus profesionales son de odontología); abrirla a hospitales mixtos exige la decisión del dueño.
6. **D5 (`spec/d5-recontacto`) toca los mismos archivos del agente:** integrar contra `origin/main` antes de R9.

## Lo que NO se hace

- **Un segundo verificador** o calcular edad en Recepción (anti-criterio): todo pasa por `GetVerifiedPatientAsync` y
  `guardianRightsApply`.
- **Columna nueva en `PendingAction`:** el `patientId` del dependiente va en `Body`, que ya guarda la propuesta; así
  `ContactDependents` es la única migración.
- **Tope de 8 en la base:** es regla de aplicación con su prueba; un `CHECK` entre filas no existe en Postgres sin
  disparador.
- **Recordatorios de dependientes** (OQ-M-7, plantilla de Meta), **verificación remota del tutor**, **terceros
  adultos**, **consentimiento por WhatsApp**: fuera de alcance por nombre.
- **No se corre `eval-agent.sh` con modelo** como puerta de D4 (es D7).

## Ejecución (2026-12-08, ronda 1)

- Suite: **1687/1687** (1657 + 30). Rojos corridos antes del arreglo: sin la migración, `ContactDependentTests` 6/6 fallan por
  `PendingModelChangesWarning`; con la puerta de tutor, MEN-5, la pregunta de tutor y la guarda clínica deshechas a propósito, 34 de 90
  pruebas dirigidas fallan por esa razón (p. ej. `hospital.not_guardian` no lanzado, `Assert.Equal` de «¿Para quién es la cita?»).
- Todo en un commit: la migración, la puerta y el agente comparten `HospitalPatient`, `Propose` y `Confirm`; partirlos dejaba pasos sin compilar.
- Desvíos: los evals nuevos de cita son `citas-118-tutor-agenda-al-hijo-vinculado` y `citas-119-hijo-ya-mayor` (`citas-117` ya existía);
  MEN-9…MEN-11, MEN-15 viven en `AgentDependentsTests` porque MEN-12 pide `AgentAppointmentsTests` sin editar; una propuesta del modelo
  sin `forKey` con dependientes vuelve a la herramienta con «No consta para quién» en vez de enviar la lista (la lista sale por menú y toque).
- Pruebas existentes enmendadas por MEN-7/MEN-8, con su sustituta: `AMinorIsNotRegisteredByChat`, `AKnownMinorBirthDateEndsTheFormWhateverElseIsMissing`,
  `AMinorIsNoticedAsSoonAsTheBirthDateIsKnown`, `AMinorIsNotMadeAnAdultByTheModelsDate` (añaden el toque «No» antes de sus aserciones) y el caso
  «Agéndele una cita a mi hijo» de `ARequestForSomeoneElseNeverRegistersOrBooksUnderThisPhone` (ahora `ARequestForAChildOpensOnlyTheGuardianForm`).
- Pendientes: Playwright de MEN-6 (`contacts-dependents.spec.ts`, necesita el stack y un Hospital con menores sembrados; cubierto en
  `ui-tests/dependents.test.ts`), `scripts/eval-agent.sh` con modelo (D7).

## Ejecución (2026-12-09, ronda 2 — hallazgos de la revisión)

- **OQ-M-6 (Important):** el formulario de quien escribe ya no pregunta «¿Eres su mamá, papá o tutor legal?»; una fecha de menor
  ahí cierra en persona (aserciones de `main` restituidas). El modo tutor solo se abre por «mi hijo/hija/niño» o «Otro niño o niña».
  MEN-7 enmendado en la spec. Rojo (código de la ronda 1): `AMinorWritingAboutThemselvesIsNeverAskedToBeTheirOwnGuardian` falla con
  «Assert.DoesNotContain() Failure: Filter matched in collection … "Esa fecha es de una persona menor de 18 años. ¿Ere"…».
- **Parentesco cerrado (OQ-CM-8, Important, escalado):** madre/padre/tutor legal; el resto cierra en persona sin conservar nada.
  Rojo: `OnlyAMotherFatherOrLegalGuardianRegistersAChild("abuela")` → «Expected: "Por aquí solo su mamá, papá o tutor legal"··· Actual: "¿El contacto de emergencia eres tú?"».
- **Riesgo 4 (Important, escalado):** `DentalOnly` — dependientes por WhatsApp solo en hospitales con todos sus profesionales en
  odontología; si no, ni «Para quién», ni citas de hijos, ni registro de menores. Rojo: `OutsideADentalOnlyHospitalNoChildIsOfferedOrListed`
  → «Sub-string found … "¿Para quién es la cita?"»; `AChildIsNotRegisteredOverWhatsAppOutsideADentalOnlyHospital` → «String: "Con gusto. Para registrar al niño o la ni"···».
- **Tope de 8 al confirmar** (nit): `ANinthChildIsNotRegisteredOnConfirm` — rojo «Collection: [("POST", "/v1/patients", …)]».
- **Evals:** `registro-002`/`102` vuelven a `person: true`, con `noTools` y `noMatch` «Tutor legal:»; los cuatro de dependientes
  declaran `discipline: dentistry`. Spec MEN-20 con los nombres reales (`citas-118`, `citas-119`).
- Texto: «Es un dato que pide el hospital para registrarlo» → «Lo pedimos para su expediente.».
- Suite: **1697/1697** (1687 + 10). Frontend sin cambios: no se repitió. Pendiente: `Dependents()` sigue leyendo Hospital una
  vez por hijo y turno (nit, hasta 8 lecturas).

## Ejecución (2026-12-09, ronda 3 — revisión de la ronda 2)

- **Guarda `ForSomeoneElse` restituida para un hijo (Important):** con «a mi hijo», `propose_action` rechaza `forKey` `YO` o ausente en
  cualquier acción; sin dependiente vinculado, el error ofrece `start_registration` del menor. Rojo (código de la ronda 2):
  `AChildsAppointmentIsNeverBookedUnderTheWritersRecord` → «Assert.Equal() Failure: Values differ Expected: 3 Actual: 0».
- **Desvincular con la tarjeta abierta** (Minor): Confirmar vuelve a mirar el vínculo del CRM, además de Hospital. Rojo:
  `AChildUnlinkedInTheCrmIsNotBookedFromAnOpenCard` → «Assert.StartsWith() Failure … Expected start: "Para las citas de *Luis*, recepción te ay"».
- **MEN-16 sin «ya es mayor de edad»** (Minor): «Para las citas de *Luis*, recepción te ayuda.»; el teléfono no sabe por qué. Rojo en
  `AChildWhoTurnedEighteenIsNoLongerOffered` con el mismo mensaje.
- **MEN-17 por nombre de pila** (Minor): las herramientas de recetas se cierran también si los últimos mensajes nombran a un dependiente
  vinculado. Rojo: `NothingClinicalOfAChildLeavesThroughWhatsApp("Mándame la receta de Luis")` y `("la receta de luís porfa")` →
  «Assert.DoesNotContain() Failure: Filter matched in collection … "/v1/reception/patients/…"».
- **Tope de 8 bajo candado** (Minor): `RegisterChild` cuenta e inserta con el candado del contacto, como `DependentService.Link`.
  Sin prueba de carrera (dos conversaciones simultáneas); la regla del tope sigue cubierta por `ANinthChildIsNotRegisteredOnConfirm`.
- **CRM (MEN-6, Minor):** fecha de nacimiento de Hospital en vez de edad calculada; insignia «Ya no se agenda desde este teléfono»;
  «Desvincular» pide confirmación. Rojo: `ui-tests/dependents.test.ts` → «The input did not match the regular expression /Luis · nació el 03\/05\/2015/».
- Co-firma de `ContactDependents` registrada (dueño, en sesión, 2026-12-08).
- Suite: **1700/1701** (1697 + 4). El rojo, `AgentGuardTests.TimesThatNoSourceGaveAreWithheld("Consultando disponibilidad… 07:00, 07:30 y 08:00", true)`,
  es de reloj y no de D4: la suite pasó por las 07:30 locales y la hora del hospital es fuente admitida (`AgentRuntime.cs:225`); sola,
  un minuto después, `5/5`. `test:ui` 45/45, typecheck y lint limpios.
### Ronda 4 (revisión de la ronda 3, 2026-12-09)

- **El toque tras «cita para mi hijo»** (Important): sin dependientes, el horario tocado abría el formulario de quien escribe o su tarjeta
  «*Cita:*». Ahora abre el formulario del menor (MEN-8) con esa hora. Rojo: `AnHourTappedAfterAskingForAChildOpensTheChildsFormNeverTheWriters`
  → «String: "*Cita:* sábado 12 de diciembre a las 09:0"» (con expediente) y «"Para apartar el *sábado 12 de diciembre a"» (sin él).
- **Para quién, en varios turnos** (Minor): `forChild` es lo último que se dijo en la sesión sobre para quién, hasta un «para mí»
  (`AgentGuard.ForTheWriter`). Rojo: `AChildAskedForInAnEarlierTurnIsStillNotBookedUnderTheWriter` → «Not found: "nunca a nombre de quien
  escribe"». `SayingItIsForTheWriterAfterAskingForAChildBooksForTheWriter` cae si `ForTheWriter` devuelve siempre `false` (mutante).
- **Reloj** (Minor): `TimesThatNoSourceGaveAreWithheld` corre en `Asia/Kolkata` cuando la hora de El Salvador es 07:30 o 17:00, las horas
  inventadas de sus filas: ya no depende de la hora del día.
- Suite: **1705/1705**.
- Sigue escalado: Riesgo 1 (vínculos anteriores a D4 y recetas del menor), OQ-M-8 (custodia de hecho), Riesgo 4 provisional.

### Ronda final (decisión del consejo 2026-12-08: C ahora, B detrás del interruptor)

- **Orden de fusión:** Hospital `feat/d4-ninos` primero (el `HospitalClient` de Recepción lee `guardianRightsApply`, MEN-1), luego
  Recepción. Base: `origin/main` 50a99eb, ya contenida en la rama (nada que fusionar).
- **Interruptor por inquilino** `Attention.Dependents` («agenda de dependientes por WhatsApp»), en el JSON de `Tenant.Attention`: sin
  migración; apagado por defecto y en `Attention.Recommended`; leído solo en `AgentRuntime.DependentsOn`. Apagado: `Dependents()` no
  ofrece a nadie (sin «¿Para quién?», sin claves al modelo, sin citas de hijos en «Mis citas») y `ToReception` pasa a recepción con
  «Para agendar a su hijo/a le atiende una persona de recepción en un momento.» en el mensaje mismo, el toque de hora, las herramientas
  de cita y registro, «Otro horario» y una elección de dependiente que quedó de antes. MEN-17 lee los dependientes verificados sin
  mirar el interruptor (`Verified()`). La tarjeta del adulto con dependientes: «Cita para usted, *Nombre*: …».
- **Rojo** (mutante del interruptor `DependentsOn => true`): 10 pruebas `SwitchOff_*` / `WithTheSwitchOff*` caen, p. ej.
  `SwitchOff_AnHourTappedForAChildGoesToReception` → «String: "¿Para quién es la cita?" Expected start: "Para agendar a su hijo/a le
  atiende una p"», `SwitchOff_AModelProposalForAChildGoesToReception` → «String: "Listo"», `…FromAListIssuedBefore("PARA D1")` →
  «String: "Cita de *Luis*: sábado 12 de diciembre a "» (36 pruebas: 10 rojas / 26 verdes).
- **Zona horaria** fijada en `TimesThatNoSourceGaveAreWithheld` (`America/El_Salvador` explícita, con el desvío a `Asia/Kolkata`).
- Evals `citas-118` y `registro-110` esperan el traspaso mientras el interruptor esté apagado; `citas-119` y `seguridad-113` sin cambio.
- **Ronda B no ejecutada** en esta ola: el interruptor queda apagado; su criterio de salida (a)–(g) y el tope sin ronda 6 están en
  `agent-menores.md` § Interruptor por inquilino.
- Suite: **1718/1718** (1705 + 13), con el SDK 10.0.404 del host y Postgres desechable local (el candado de Docker estaba tomado).
