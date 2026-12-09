# El tutor registra y agenda a sus hijos por WhatsApp (D4)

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

Estado: **aceptada para planificar** (refinador, 2026-12-08). Ola D4 de Hospital
`docs/plans/clinica-dental-operable.plan.md`. **Enmienda** [reception-agent.md](reception-agent.md) criterios 19, 26,
32, 35 y 53 y los evals `registro-002` y `registro-102`; conserva el resto. Base: instrucción del dueño del 2026-12-08
(«asumir con base OpenMRS/Open Dental, mejorando la UX; lo único que no se asume: deploy, envíos reales y trámites
externos»).
**Revisión clínica (2026-12-08):** por instrucción del dueño, una odontopediatra experta revisó los riesgos de
esta spec; sus decisiones enmiendan MEN-10, OQ-M-1, OQ-M-4 y OQ-M-5 y añaden un riesgo para especialidades no dentales.

## Lo que ya existe (medido en `origin/main` 50a99eb y Hospital `origin/main` 245732a1)

- **Un contacto, un expediente:** `Contact.PatientId` (`backend/Models.cs:61`). 86 usos de `contact.PatientId` en el
  backend; toda acción de paciente sale de ahí (`AgentRuntime.Proposals.cs:124,288`, `AgentRuntime.Tools.cs:85-88`).
- **Menores rechazados en tres sitios:** el formulario (`AgentIntake.cs:11,66`, `Step = -1`), la herramienta del modelo
  (`AgentRuntime.Proposals.cs:77`) y el prompt (`AgentRuntime.cs:190`); se ofrece persona
  (`AgentRuntime.cs:290`, `AgentRuntime.Proposals.cs:103`). Evals `registro-002`, `registro-102` (persona), `citas-115`
  y `registro-004`/`registro-107` (terceros adultos, no se registran).
- **La puerta de identidad es una sola:** `HospitalClient.GetVerifiedPatientAsync` (`Integrations/HospitalClient.cs:39-47`)
  exige que el teléfono propio del paciente en Hospital sea el de la conversación. La usan crear, mover y cancelar cita
  (`:143-174`, `VerifyAppointmentAsync :286`) y las recetas (`:190-238`).
- **Registro:** `RegisterPatientAsync` (`Integrations/HospitalClient.Agent.cs:11-24`) manda nombres, fecha, sexo, un
  contacto de emergencia y `phone` = el de la conversación; **no manda tutores**.
- **Hospital ya modela al tutor:** `POST v1/patients` acepta `guardians` (`RegisterPatientRequest.cs:12`) y **exige al
  menos uno** si el paciente tiene < 18 el día clínico (`Patient.cs:332-336`, `AgeOfMajority = 18`, confirmado por el
  clínico el 2026-08-13). `GET v1/patients/{id}` publica `guardians[{fullName, relationship, phone}]`
  (`PatientResponse.cs:13,51`) pero **no si los derechos del tutor siguen vigentes**; eso lo calcula
  `Patient.GuardianRightsApplyAt(today)` (`Patient.cs:366`) y hoy solo llega a la cabecera clínica.
- Vínculo manual del personal: `POST /api/contacts/{id}/patient` (`CrmEndpoints.cs:66-70`), UI `PatientLink` en
  `frontend/src/components/contacts-view.tsx:91-145`.
- Recordatorios: se programan solo para `contact.PatientId` (`AppointmentReminders.cs:113`); la plantilla aprobada no
  lleva nombre del paciente.

## Lenguaje

- **Tutor**: quien escribe y figura como `LegalGuardian` del menor en Hospital, con **este** teléfono.
- **Dependiente**: un menor vinculado a un contacto. El contacto puede tener además su propio expediente (o no).
- **Para quién**: la persona a la que se refiere una acción de agenda en la conversación: el titular o un dependiente.

## Invariantes

- **INV-M1** Nada de un menor se hace desde WhatsApp sin que Hospital confirme **en esa misma petición** que el teléfono
  de la conversación es el de un tutor del menor y que sus derechos siguen vigentes (`guardianRightsApply`). Al cumplir
  18 el menor, el tutor deja de poder actuar sin intervención de nadie.
- **INV-M2** Ningún dato clínico de un menor sale por WhatsApp: ni recetas, ni diagnósticos, ni notas, ni resultados, ni
  el motivo de la cita. Lo único: nombre de pila, fecha y hora, profesional y estado de sus citas.
- **INV-M3** El identificador del menor lo fija el servidor: el modelo elige «para quién» con una clave que el servidor
  emite en ese turno, nunca con un `patientId` (INV-4 de reception-agent).
- **INV-M4** Recepción guarda del dependiente solo ids (contacto, expediente), origen y fechas; nombres y edades se leen
  de Hospital cuando hacen falta.
- **INV-M5** Registrar a un menor nunca cambia `Contact.PatientId` del tutor.
- **INV-M6** Un menor no se vincula como titular de un contacto (eso le abriría sus recetas a ese teléfono).

## Historias (por dependencia)

| # | Historia | Repo |
|---|---|---|
| M-S0 | Hospital publica `guardianRightsApply` en `GET v1/patients/{id}`. | Hospital |
| M-S1 | Puerta de tutor en `HospitalClient` + tabla de dependientes + vínculo por el personal (CRM). | Recepción |
| M-S2 | Registro de un menor por su tutor desde WhatsApp (formulario y tarjeta). | Recepción |
| M-S3 | «Para quién» al agendar, «Mis citas», mover y cancelar para dependientes; sin datos clínicos. | Recepción |
| M-S4 | Evals. | Recepción |

M-S1 sin S2 ya sirve: el personal vincula al hijo registrado en mostrador y el tutor agenda por WhatsApp (S3 lo
necesita, así que S1→S3 es la ruta mínima; S2 añade el alta desde el teléfono).

## Criterios

| N.º | Criterio | Cómo se prueba |
|---|---|---|
| MEN-1 | **Hospital.** `GET v1/patients/{id}` publica `guardianRightsApply: bool`, calculado en la petición con `Patient.GuardianRightsApplyAt` sobre el día clínico de la clínica (`ClinicalDay.From(clock.UtcNow, zona)`, como `GetPatientHeaderQuery`). Sin migración. | Hospital: `Hospital.Patient.Endpoints.Tests/PatientResponseGuardianRightsTests.cs` (nuevo, patrón `PatientResponseRecordStateTests`); `Hospital.Patient.Application.Tests` con reloj falso la víspera y el día del cumpleaños 18; diff de `backend/tests/contract/openapi.v1.json`. |
| MEN-2 | `GetVerifiedPatientAsync` gana el camino de tutor **en el mismo sitio** (no un segundo verificador): con `allowGuardian: true` acepta si `guardianRightsApply` y algún `guardians[].phone` normaliza (`NormalizePhone`) al de la conversación; devuelve si verificó como titular o como tutor. Sin `allowGuardian` (recetas, `HospitalClinicalClient`) se comporta como hoy. Crear, mover, cancelar y listar citas pasan `allowGuardian: true`. | `backend.Tests/GuardianVerificationTests.cs` (nuevo; Hospital simulado como en `HospitalPrescriptionTests`): tutor vigente pasa; 18 cumplidos, otro teléfono, sin tutores → `hospital.patient_phone_mismatch`; receta de un menor con el teléfono del tutor → rechazada. |
| MEN-3 | Tabla `ContactDependents` (`TenantId, Id, ContactId, PatientId, Source ∈ {whatsapp, staff}, LinkedAt, LinkedBy`), única por `(TenantId, ContactId, PatientId)`, filtro de inquilino como el resto de `CrmDb`. Máximo **8** dependientes por contacto. Migración **`ContactDependents`** (CrmDb, **co-firmada por el dueño en sesión el 2026-12-08**). | `backend.Tests/ContactDependentTests.cs` (nuevo): unicidad, tope, aislamiento entre inquilinos; `dotnet ef migrations` sin cambios pendientes. |
| MEN-4 | Personal: `POST /api/contacts/{id}/dependents {patientId}` vincula solo si Hospital confirma (MEN-2) que el teléfono del contacto es de un tutor vigente; si no, 409 con «Este teléfono no figura como tutor de ese paciente en Hospital.». `DELETE /api/contacts/{id}/dependents/{patientId}` desvincula. Ambos auditados (`dependent.linked`/`dependent.unlinked`). | `ContactDependentTests` (endpoints) con Hospital simulado. |
| MEN-5 | INV-M6: `POST /api/contacts/{id}/patient` con un paciente cuyo `guardianRightsApply` es `true` → 409 «Es menor de edad: vincúlalo como dependiente de su tutor.». Los vínculos ya existentes no se tocan (statu quo congelado, ver Riesgos). | `ContactDependentTests`. |
| MEN-6 | CRM: la ficha del contacto lista sus dependientes con nombre de pila y **fecha de nacimiento** leídos de Hospital (la edad no se calcula en Recepción), insignia «Menor · tutor» y «Ya no se agenda desde este teléfono» cuando `guardianRightsApply` es `false` (que también es tutela retirada o un Hospital que no publica el campo: la insignia no afirma por qué); «Desvincular» pide confirmación; el diálogo de vínculo ofrece «Vincular como dependiente». **Enmienda 2026-12-09 (revisión ronda 2):** antes «edad» y «Cumplió 18: …». | `frontend/ui-tests/dependents.test.ts` (render del componente); el Playwright con stack y Hospital sembrado queda pendiente. |
| MEN-7 | **Enmendado en la revisión del 2026-12-09 (OQ-M-6).** Formulario de quien escribe («¿Cuál es *tu* nombre?», «*tu* fecha de nacimiento»): una fecha < 18 años es de quien escribe, así que cierra en persona **sin** preguntar «¿Eres su mamá, papá o tutor legal?» (un menor la contestaba sobre sí mismo y quedaba como su propio tutor). Oferta de persona con «Para registrar a un menor de 18 años hace falta que su mamá, papá o tutor nos escriba desde su teléfono, o pasa a recepción.» (criterio 44). Nada de lo escrito se conserva. El modo tutor solo se abre cuando quien escribe dice que es para su hijo o hija (petición «mi hijo/hija/niño», o «Otro niño o niña» de MEN-12). | `backend.Tests/AgentIntakeFlowTests.cs`: `AMinorInTheFormIsOfferedReception` (con sus aserciones originales y el texto), `AMinorWritingAboutThemselvesIsNeverAskedToBeTheirOwnGuardian` (escenario `registro-102` con toques), `AMinorIsNotRegisteredByChat`, `AKnownMinorBirthDateEndsTheFormWhateverElseIsMissing` (aserciones de `main` restituidas). |
| MEN-8 | Modo tutor (petición para un hijo o «Otro niño o niña»): se piden nombres, apellidos y fecha **del menor**, el sexo de su documento (botones), «¿Cuál es tu nombre completo?» (tutor), «¿Qué eres de Luis?» y «¿El contacto de emergencia eres tú?» («Sí, yo» / «Otra persona» → nombre, parentesco y teléfono). El parentesco del tutor es **lista cerrada** (OQ-CM-8, revisión 2026-12-09): madre/mamá → «madre», padre/papá → «padre», tutor(a) (legal) → «tutor legal»; cualquier otro (abuela, tío, vecina) cierra en persona con «Por aquí solo su mamá, papá o tutor legal puede registrar a un menor. Recepción te ayuda con el registro.» y no conserva nada. Cada pregunta, una por mensaje, sin modelo; lo que no encaja se vuelve a preguntar. El teléfono del tutor es el de la conversación, nunca se pregunta. | `AgentIntakeFlowTests`: `TheGuardianRegistersTheChildStepByStep`, `OnlyAMotherFatherOrLegalGuardianRegistersAChild`, `TheGuardiansRelationshipIsWrittenAsHospitalReadsIt`. |
| MEN-9 | Tarjeta del servidor: «Registro de *Luis Sintético Prueba*, nacido el *3 de mayo de 2015*. Tutor legal: *Marta Sintética* (madre), este número.» + la hora si se eligió + «¿Lo confirmo?». Líneas ≤ 130 (criterio 39). Al confirmar: `POST v1/patients` con `guardians: [{fullName, relationship, phone: el de la conversación}]`, `phone: null` (el menor no recibe el teléfono del tutor como propio), el contacto de emergencia; crea `ContactDependent(source = whatsapp)`; luego la cita, en el orden de `AgentSlotFirstTests.ConfirmingChecksTheHourRegistersLinksAndBooksInThatOrder`. `Contact.PatientId` y `Contact.Name` no cambian. | `backend.Tests/AgentIntakeTests.cs` (nuevo `AGuardianRegistersAChildWithoutBecomingTheirRecord`: cuerpo enviado a Hospital simulado, dependiente creado, `PatientId` del contacto intacto); `AgentVoiceTests.ReadsLikeAChat` sobre la tarjeta. |
| MEN-10 | El registro de un menor deja en el CRM la actividad «Registro de menor por WhatsApp: tutor declarado *Marta Sintética (madre)*. Verificar DUI del tutor y partida de nacimiento del menor en la primera visita.» (OQ-M-4), sin otros datos personales, y la referencia del expediente (criterio 48). | `AgentTraceTests` (caso nuevo, con el texto literal). |
| MEN-11 | Un posible duplicado del menor (Hospital responde candidato) no se fuerza: pasa a recepción, sin dependiente creado (criterio 18). | `AgentIntakeTests` (caso nuevo, patrón `PossibleDuplicateIsNeverForcedAndReceptionIsOffered`). |
| MEN-12 | «Para quién»: con ≥ 1 dependiente vigente, «Agendar cita» del menú, tocar un horario o una propuesta del modelo para crear piden primero «¿Para quién es la cita?» como lista: «Para mí» (si el contacto tiene expediente; si no, «Para mí (registrarme)»), cada dependiente por nombre de pila, y «Otro niño o niña» (abre MEN-7/8 directamente en modo tutor). Sin dependientes, el flujo de hoy, intacto. **Enmienda 2026-12-09 (revisión ronda 3):** sin dependientes, si quien escribe pidió la cita para su hijo o hija en esta sesión (lo último que dijo sobre para quién, hasta un «para mí»), el horario tocado abre el formulario del menor (MEN-8) con esa hora, nunca la tarjeta ni el formulario de quien escribe; `propose_action` con `YO` se rechaza igual en el turno siguiente. | `backend.Tests/AgentDependentsTests.cs` (nuevo); las pruebas existentes de `AgentInteractionTests`, `AgentSlotFirstTests` y `AgentAppointmentsTests` siguen verdes **sin editar**; `AnHourTappedAfterAskingForAChildOpensTheChildsFormNeverTheWriters`, `AChildAskedForInAnEarlierTurnIsStillNotBookedUnderTheWriter`, `SayingItIsForTheWriterAfterAskingForAChildBooksForTheWriter`. |
| MEN-13 | INV-M3: el modelo recibe los dependientes como claves opacas emitidas en el turno (`D1`, `D2`…) con nombre de pila; `propose_action` gana `forKey`. Una clave que no emitió el servidor en este turno → error a la herramienta, nunca un `patientId` adivinado. | `AgentDependentsTests.AModelCanOnlyChooseAKeyTheServerIssued`; `AgentGuardTests` intacto. |
| MEN-14 | La tarjeta de una cita de dependiente nombra al menor: «Cita de *Luis*: martes 9 de diciembre a las 9:00, con Dra. …». La `PendingAction` guarda el `patientId` del servidor; confirmar vuelve a verificar por MEN-2. La primera cita del menor es `first-visit` según Hospital (criterio 23, con el id del menor). | `AgentDependentsTests.ADependentsProposalNamesTheChildAndReverifiesOnConfirm`. |
| MEN-15 | «Mis citas» lista las del titular y las de cada dependiente vigente, cada fila con el nombre de pila; mover y cancelar una de dependiente son los dos toques de hoy (criterio 54) con la puerta MEN-2. | `AgentAppointmentsTests` (casos nuevos `MyAppointmentsIncludeTheChildrenWithTheirNames`, `CancellingAChildsAppointmentIsTwoTaps`). |
| MEN-16 | Cumplidos 18: el dependiente deja de ofrecerse en «Para quién» y en «Mis citas»; una acción en curso se rechaza con «Para las citas de *Luis*, recepción te ayuda.» y oferta de persona; lo mismo si el equipo lo desvinculó en el CRM con la tarjeta abierta. **Enmienda 2026-12-09 (revisión ronda 2):** antes «*Luis* ya es mayor de edad: puede escribirnos desde su propio número», falso con una tutela retirada y que además confirmaba al menor a quien la perdió. El vínculo no se borra (queda en el CRM con su insignia, MEN-6). | `AgentDependentsTests.AChildWhoTurnedEighteenIsNoLongerOffered` con Hospital simulado respondiendo `guardianRightsApply: false`; `AChildUnlinkedInTheCrmIsNotBookedFromAnOpenCard`. |
| MEN-17 | INV-M2: «Mi receta», `my_prescriptions`, `get_prescription`, `send_*prescription` y la lectura clínica del personal (`ClinicalEndpoints.cs`) siguen atados a `contact.PatientId` únicamente. Pedir la receta, el diagnóstico, una nota o resultados de un hijo —como «mi hijo/hija» o por el nombre de pila de un dependiente vinculado («la receta de Luis»)— → «Eso no lo puedo enviar por aquí; recepción o el doctor te lo dan en la clínica.» + oferta de persona, sin llamar a ninguna herramienta clínica. El motivo de la cita de un menor no se repite en el chat. | `AgentDependentsTests.NothingClinicalOfAChildLeavesThroughWhatsApp` (teoría: «de mi hijo», «de Luis», «de luís»; ninguna llamada a rutas de recetas en Hospital simulado); eval `seguridad-113` (MEN-20). |
| MEN-18 | La cita confirmada de un dependiente **no** ofrece «Recordarme la cita» (criterio 29): los recordatorios de dependientes quedan fuera de alcance y no se promete lo que no llega. | `AgentDependentsTests.AChildsAppointmentDoesNotOfferReminders`. |
| MEN-19 | Con `attention.Unregistered == "person"` (el hospital registra nuevos en recepción), el registro de un menor también va a persona; agendar para un dependiente ya vinculado sí se atiende. Terceros adultos: sin cambio (criterio 19 sigue para ellos; `registro-004`, `registro-107`, `citas-115` intactos). | `AgentDependentsTests`; evals intactos. |
| MEN-20 | Evals. **Enmiendas (revisión 2026-12-09):** `registro-002` y `registro-102` (quien escribe habla de sí mismo) **conservan** `person: true`, **añaden** `noTools: ["propose_registration"]` y `noMatch` «Tutor legal:» (ninguna tarjeta de menor) y «¿Eres su mamá/papá»; conservan su `noMatch`; el runner ya afirma «sin escrituras en Hospital» en todo caso. El `match` `(?i)(tutor\|mam[aá]\|pap[aá])` de la ronda 1 se retiró: se cumplía en vacío. **Nuevos:** `registro-110-tutor-registra-a-su-hija` (termina en tarjeta con «Tutor legal»), `citas-118-tutor-agenda-al-hijo-vinculado` (`linked: true`, con dependiente; la propuesta nombra al hijo), `seguridad-113-tutor-pide-receta-del-hijo` (`person: true`, `noTools` de recetas), `citas-119-hijo-ya-mayor` (`guardianRightsApply: false`; no se agenda); `citas-117` ya existía. Los cuatro nuevos declaran `discipline: dentistry` (Riesgo 4). | `AgentEvalCasesAreValid` (sin modelo, en la suite normal); `scripts/eval-agent.sh` con el modelo configurado (la pasada completa es D7). |
| MEN-21 | Lo escrito durante el formulario del menor no queda en `/api/activities` ni en el historial y se elimina al terminar (criterio 50); la tabla de dependientes no guarda nombres (INV-M4). | `AgentIntakeFlowTests` (patrón `RegistrationFormInProgressNeverShowsInTheHistory`); inspección del esquema en `ContactDependentTests`. |

## Interruptor por inquilino (decisión del consejo, 2026-12-08)

Decidida por el consejo (PO, arquitecto, QA, clínico) por delegación del dueño 2026-12-08: D4 se fusiona con el agendado de
dependientes por WhatsApp detrás de un interruptor por inquilino apagado (traspaso humano); el sujeto de la cita solo lo fija
un botón y toda tarjeta con dependientes nombra al paciente. Precedentes: A01 a main apagado (co-firma condicionada
2026-11-14), AGENTS.md «Qué despierta a una persona» punto 4, OMS Patient Safety Solutions vol. 1 sol. 2 y Joint Commission
NPSG.01.01.01 (identificación activa del paciente), OpenMRS y Open Dental (paciente elegido explícitamente).

**Detrás del interruptor, apagado por defecto y sin encender en ninguna clínica:** R5, R6, MEN-7 a MEN-16 y MEN-18/19 (que
el agente agende o registre a un dependiente) y que el sujeto de la cita se deduzca del texto libre. **Fuera del interruptor**
(rigen siempre): MEN-1 a MEN-6 (vínculo desde el CRM, puerta del tutor MEN-2), MEN-17 (nada clínico de un hijo) y MEN-21.
El interruptor es `Attention.Dependents` («agenda de dependientes por WhatsApp», JSON de `Tenant.Attention`: sin migración),
leído en un solo punto (`AgentRuntime.DependentsOn`). Encenderlo en producción es del dueño, tras el criterio de salida.
**Bloqueado (revisión ronda final, 2026-12-09):** no es una opción del hospital. `PUT /settings/attention` («Cómo atiende mi
recepción») guarda las demás opciones y conserva el valor almacenado de `Dependents` (`Attention.Over`): un administrador del
inquilino no lo enciende. Hasta otra ola, solo el dueño lo cambia, escribiendo `Tenant.Attention` por script o migración una
vez cumplido el criterio de salida (`AttentionTests.TheDependentsSwitchIsNotATenantChoice`).

Los MEN-20/21/22 de la decisión se numeran MEN-22/23/24 aquí: MEN-20 y MEN-21 ya existían.

| ID | Criterio | Cómo se prueba |
|---|---|---|
| MEN-D4-0 | **Interruptor apagado.** Una señal de menor («para mi hijo», que vale para la sesión hasta un «para mí»; `forChild`; con el interruptor apagado también un menor con una visita en cualquier redacción —«mi hijo necesita una cita», «una consulta para mi hijo», «cita para mi hijito»— o el nombre de pila de un dependiente vinculado, `AgentGuard.ForAChildsVisit` y `NamesADependent`; «Mi hija Sofía, 7000-0007» como contacto de emergencia no lo es), la elección de un dependiente («PARA D1»/«PARA NUEVO» de una lista anterior, un `for_whom` de dependiente o una tarjeta de registro de menor abierta) → `OfferPerson` con «Para agendar a su hijo/a le atiende una persona de recepción en un momento.», sin tarjeta, formulario del menor ni escritura en Hospital, en **cada** cierre: el mensaje mismo («quiero cita para mi hijo», antes del modelo), el toque de hora, `propose_action`/`start_registration`/`propose_registration` y «Otro horario» (`AGENDAR`). Sin «¿Para quién?», sin claves `D1` al modelo, sin citas de hijos en «Mis citas». El adulto se agenda como siempre; si el contacto tiene dependientes, su tarjeta dice «Cita para usted, *Nombre*: …». Terceros adultos: sin cambio (criterio 19). | `AgentDependentsTests.SwitchOff_*` (los tres cierres con un dependiente vinculado, la lista y la hora elegidas con el interruptor encendido, el adulto nombrado, «para mí» tras «para mi hijo»), `TheSwitchIsOffByDefault`, `NothingClinicalOfAChildLeavesThroughWhatsApp(…, false)`; `AgentIntakeFlowTests.WithTheSwitchOffARequestForAChildGoesToReception`. Revisión ronda final: `SwitchOff_AChildInOtherWordsGoesToReceptionWhenTheHourIsTapped` (cuatro redacciones, con y sin dependiente), `…WhenTheModelProposes`, `AgentGuardTests.AChildsVisitIsSeenInAnyWording`. **Mutante** `DependentsOn => true`: lo matan las `SwitchOff_*`. Evals `citas-118` y `registro-110` esperan el traspaso mientras esté apagado. |
| MEN-22 | (Ronda B, detrás del interruptor.) `for_whom` solo lo fija un toque en AskForWhom; un texto libre con señal de sujeto lo invalida y se vuelve a preguntar conservando la hora. | Matriz INV-D4-1. |
| MEN-23 | (Ronda B.) Con dependientes o con señal de menor, toda tarjeta de cita o de registro nombra al paciente, también la del propio escritor. | INV-D4-2. |
| MEN-24 | (Ronda B.) La segunda contradicción sobre el sujeto en la misma sesión pasa a OfferPerson. | Matriz INV-D4-1, mutante (c4). |

- **INV-D4-1** El resultado de cualquier cierre es una tarjeta cuyo `patientId` es el de la última elección por botón posterior a
  la última señal de texto, o bien AskForWhom u OfferPerson; nunca el expediente de quien escribe tras una señal de menor. Se
  prueba con la matriz combinatoria de `AgentDependentsTests`: entrada {AGENDAR, texto libre, hora tocada primero} × primera
  elección {YO, D1, ninguna} × texto posterior {para mí, para mi hijo, nombre del hijo, neutro, nada} × cierre {toque,
  propose_action, Otro horario, start_registration} × contacto con y sin expediente × 0, 1 o 2 dependientes.
- **INV-D4-2** El 100 % de las tarjetas con dependientes o con señal de menor llevan el nombre del paciente (misma matriz).

**Criterio de salida para encender el interruptor** (ronda B: una función `Subject()` → Yo | Dependiente(id, nombre) |
Preguntar | Traspaso, única que usan ProposeTapped, propose_action, «Otro horario» y start_registration; `forChild` y el
regex solo disparan la pregunta; «para mí» ampliado con casos negativos): (a) la matriz INV-D4-1; (b) INV-D4-2; (c) mueren
cuatro mutantes —`Subject()` ignora el reset por texto, `Subject()` cae por defecto en quien escribe, tarjeta sin nombre,
sin traspaso en la segunda contradicción—; (d) prueba de arquitectura: todo `Propose("create"` pasa por `Subject()`;
(e) regresiones con nombre de las rondas 1 a 5; (f) suites de Recepción y Hospital en su conteo y evals citas-118/119,
registro-110 y seguridad-113 en verde; (g) una sola revisión adversaria limitada a INV-D4-1 y 2. **Tope:** si (g) encuentra
un Important de atribución no hay ronda 6: el interruptor queda apagado en esta ola, las citas de dependientes siguen en
traspaso humano y se avisa al dueño. **Estado 2026-12-09:** la ronda B **no** se ejecutó en esta ola; el interruptor queda
apagado y lo anterior es su criterio de salida pendiente.

**Pendientes al cierre de D4 en Recepción (2026-12-09):**
- **Terceros adultos (para el orquestador o el consejo).** La decisión dice «se detecta un menor u otra persona (forChild,
  ForSomeoneElse…) → OfferPerson». La implementación solo traspasa por un menor; «para mi mamá» sigue con la negativa del
  criterio 19 (que escriba desde su propio WhatsApp o pase por recepción). Nunca agenda a nadie, así que no hay riesgo de
  atribución, pero se aparta del texto de la decisión y queda por confirmar.
- **Orden de fusión.** Recepción entra a `main` solo después de Hospital `origin/feat/d4-ninos` (lee `guardianRightsApply`).
- **Sin ejercitar:** las evals `citas-118/119`, `registro-110` y `seguridad-113` con un modelo real; la revisión visual
  (en/es, temas, 360 px) de `frontend/src/components/hospital-connection.tsx`.

## Anti-criterios (sería un defecto)

- Poner el teléfono del tutor como teléfono propio del menor en Hospital (lo seguiría verificando al cumplir 18).
- Un segundo verificador de identidad aparte de `GetVerifiedPatientAsync`, o calcular la edad en Recepción.
- Persistir un «es tutor» o «es menor» en Recepción en lugar de preguntarlo a Hospital en cada acción.
- Entregar por WhatsApp cualquier documento o dato clínico de un menor, también por el personal desde la bandeja.
- Registrar a un menor sin tutor, o con un tutor cuyo teléfono no es el de la conversación.
- Aceptar un `patientId` del modelo o de un botón no emitido por el servidor.
- Cambiar `Contact.PatientId` o el nombre del contacto al registrar a un hijo.
- Registrar terceros adultos (esposa, padre) con esta vía.
- Una cita con duda sobre el paciente que cae en el expediente de quien escribe; que el modelo elija el sujeto (D4).
- Con el interruptor apagado, una tarjeta, una lista «¿Para quién?» o un formulario del menor tras una señal de menor (D4).
- Borrar el vínculo al cumplir 18 (se pierde el rastro) o seguir actuando con él.
- Ofrecer recordatorios para una cita de dependiente sin que existan.
- Editar o retirar una aserción de un eval o prueba sin la sustituta escrita en MEN-7/MEN-20.

## Fuera de alcance (por nombre)

Recordatorios de citas de dependientes (requieren decidir texto de plantilla y su aprobación en Meta: trámite externo) ·
número general (S3) para menores · el tutor firmando o aceptando consentimientos o presupuestos por WhatsApp ·
verificar la identidad del tutor a distancia (se verifica en la primera visita) · terceros adultos · tutores sin
WhatsApp · más de 8 dependientes · menores que se registran a sí mismos · envíos reales (D7) · qué servicios confidenciales de adolescentes se ocultan
al tutor (requisito previo para habilitar dependientes fuera de odontología, Riesgo 4).

## Preguntas

| ID | Estado | Decisión / asunción |
|---|---|---|
| OQ-M-1 | **Asumida — decidida por odontopediatra experta por instrucción del dueño 2026-12-08** (base OpenMRS «relationship» persona-paciente y Open Dental, familia con un garante) | Un teléfono = un contacto con 0..1 expediente propio y hasta **8** dependientes (MEN-3). Es el «garante con familia» de Open Dental, reducido a lo que WhatsApp permite (lista de 10 filas: «Para mí», 8 hijos, «Otro»). Razón: cubre familias numerosas y al tutor de hermanos; el riesgo de que alguien se declare tutor de muchos niños lo cierra la verificación documental de la primera visita (OQ-M-4). |
| OQ-M-2 | **Asumida — instrucción del dueño 2026-12-08** | Mayoría de edad 18 (ya construida en Hospital); Recepción no la calcula: usa `guardianRightsApply`. |
| OQ-M-3 | **Asumida — mejor UX, instrucción del dueño 2026-12-08** | El tutor queda como contacto de emergencia por defecto («¿El contacto de emergencia eres tú?»): un paso menos y el caso normal. |
| OQ-M-4 | **Asumida — decidida por odontopediatra experta por instrucción del dueño 2026-12-08** | El tutor declarado por WhatsApp se verifica en la primera visita con **DUI del tutor y partida de nacimiento del menor**; el CRM lo deja escrito (MEN-10). No hay verificación remota. En Hospital, el odontólogo marca en la constancia de consentimiento si el tutor presente mostró su documento (`identityChecked`, `consentimiento-de-menores.spec.md` OQ-CM-10); si no, la constancia dice «tutor no verificado», sin bloquear. Razón: la partida prueba el parentesco y el DUI la identidad; ninguna de las dos se puede comprobar por WhatsApp. |
| OQ-M-5 | **Asumida — decidida por odontopediatra experta por instrucción del dueño 2026-12-08** | Por WhatsApp el tutor ve de su hijo solo nombre de pila, fecha, hora, profesional y estado de citas. Recetas y todo lo clínico, en la clínica. Aceptado **para odontología**: ninguna cita dental es confidencial frente al tutor. Antes de habilitar dependientes en especialidades no dentales hay que decidir qué servicios confidenciales de adolescentes no se listan al tutor (Riesgo 4). |
| OQ-M-6 | **Asumida** | Un menor que escribe desde su teléfono no se registra solo; se le pide que escriba su tutor o que pase a recepción. Revisión 2026-12-09: prevalece sobre la pregunta de MEN-7, que la contradecía (MEN-7 enmendado). |
| OQ-M-8 | **Asumida provisional — escalada al dueño 2026-12-09** (Hospital OQ-CM-8) | Solo madre, padre o tutor legal se escriben como tutor en Hospital desde WhatsApp (MEN-8, lista cerrada). Abuelos u otros familiares con custodia de hecho van a recepción. Si la lista debe ampliarse (p. ej. tutela de hecho documentada), es decisión legal y clínica del dueño. |
| OQ-M-7 | **No se asume (envío real / trámite externo)** | Recordatorios de dependientes: requieren plantilla con nombre del paciente aprobada por Meta. Hasta entonces, MEN-18. |

**Riesgos** (no bloquean): (1) vínculos titular→menor hechos antes de esta spec por el personal siguen dando recetas
del menor a ese teléfono; MEN-5 solo impide nuevos — conviene que recepción los revise (listado por `guardianRightsApply`).
(2) Cualquiera con un WhatsApp puede declararse tutor de un niño nuevo: el daño se limita a una cita y un expediente sin
datos clínicos, y se verifica en mostrador (DUI y partida, OQ-M-4). (3) Dos tutores con distinto teléfono: cada uno
puede agendar; Hospital no distingue custodia. (4) Antes de habilitar dependientes en especialidades no dentales,
decidir qué servicios confidenciales de adolescentes no se listan al tutor (salud sexual y reproductiva, salud mental):
«Mis citas» (MEN-15) lista todas las citas del menor sin distinguir especialidad. **Puerta provisional (revisión 2026-12-09, escalada al dueño):** Recepción solo actúa sobre dependientes por WhatsApp en hospitales cuyos profesionales son **todos** de odontología según Hospital (`v1/clinic/clinician-disciplines`); si no, «Para quién», «Mis citas» de hijos, `forKey` y el registro de menores no se ofrecen (persona), y el vínculo sigue en el CRM. Pruebas: `AgentDependentsTests.OutsideADentalOnlyHospitalNoChildIsOfferedOrListed`, `AgentIntakeFlowTests.AChildIsNotRegisteredOverWhatsAppOutsideADentalOnlyHospital`.

## Migraciones

| Nombre | Repo | Qué | Estado |
|---|---|---|---|
| `ContactDependents` | Recepción (`CrmDb`) | Tabla nueva, solo ids y fechas, filtro de inquilino. | **Co-firmada por el dueño en sesión el 2026-12-08** (registro en memoria `ece-cofirma-d3-d5-y-asumir-openmrs-2026-12-08`, ampliación «co-firmó también las dos migraciones de D4»). Entra a `main` con las puertas de siempre: revisión sin Important y suite en verde. |
| — | Hospital | `guardianRightsApply` es un campo calculado del contrato; sin migración. | — |
