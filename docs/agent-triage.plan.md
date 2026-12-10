# Plan: triaje de la conversación (TRI)

Spec: [agent-triage.md](agent-triage.md) (aceptada para planificar, `a898110`). Base medida: Recepción `origin/main` `1f084c6`.
Las líneas citadas son de esa base.

**El plan no está listo para implementarse entero.** Los pasos 0 a 2 se pueden hacer ya. El paso 3, que cablea `Triage` en el
runtime, **no puede quedar verde** con la spec tal como está: la propia spec lo prohíbe en TRI-12, TRI-15 y en un anti-criterio
(«ninguna prueba existente editada»), pero aplicar sus reglas al código de `main` `1f084c6` rompe pruebas existentes en tres
grupos (A, B y C), y la definición de «Respuesta al formulario» pierde un menor dicho en el mismo turno (D). El refinador tiene que enmendar la spec antes del paso 3. Ninguno es una ambigüedad clínica.

## 0. Bloqueos: enmiendas a la spec antes del paso 3

La spec exige «ninguna prueba existente editada» (TRI-12, TRI-15 y el anti-criterio sobre `AgentIntakeFlowTests` y
`AgentGuardTests`). Sus propias reglas rompen estas pruebas de `main`. El refinador decide cada caso por escrito y la
enmienda va en `agent-triage.md` antes del paso 3. Ninguno es clínico.

| # | Prueba que cae | Por qué cae | Propuesta del plan |
|---|---|---|---|
| A | `AgentGuardTests.NoSlotWithinEightHoursAsksWhetherItIsAnEmergency`, fila `(30, true, 0, false)` (`AgentGuardTests.cs:201`) | Con la pregunta abierta, el paciente responde «No, ¿qué hay mañana?». No es un «no» puro, así que la regla (2) lo hace `Urgent` y la prueba espera `agent`. | Cambiar **sólo la entrada** a «No», como hizo `feat/d5-recontacto`. La aserción (no volver a preguntar) no cambia. TRI-15 debe nombrar esta fila. |
| B | `AgentIntakeFlowTests.ARequestForSomeoneElseGetsNoTappableHoursWithoutARecord` (`:190`) | «Quiero una cita para mi papá» pasa a `OtherPerson`: traspaso sin modelo. La prueba exige `model.Calls == 2` y la lista retenida en el prompt. | Retirarla citando TRI-9. Su intención (no ofrecer horarios a un tercero) la cubre con más fuerza `Another_adult_goes_to_a_person`. TRI-15 debe nombrarla. |
| C | `AgentIntakeFlowTests.ARelationshipSaidInFrontOfTheContactsNameIsNotAskedAgain` (`:379`), la prueba de `:348`, y `AgentEvidenceTests` (la constante `S`, `:18`, y `:103`, `:115`) | «Mi hija Sofía Sintética, 7000-0007», dicho **sin que nadie lo pidiera** en un autorregistro, es «mi hija sin edad», o sea señal de menor según «Lenguaje». INV-TRI-5 sólo exime la respuesta al formulario. Resultado: traspaso a mitad de un registro adulto. | Añadir **OQ-TRI-9 (asumida)**: un pariente seguido, en la misma cláusula, por un nombre y un teléfono (7 dígitos o más) es un dato de contacto y no una señal de menor ni de otra persona. Filas nuevas: T-65 «Mi hija Sofía Sintética, 7000-0007» ⇒ `Model`, T-66 «mi hija Sofía necesita cita» ⇒ `Minor`. La alternativa es editar unas seis pruebas y aceptar el sobre-traspaso. Eso lo decide el refinador, no el plan. |

| D | Ninguna de `main`: el defecto está en la definición (revisión de la ronda 2). | «Respuesta al formulario» es **cualquier** mensaje del turno cuando el agente preguntó el contacto (`registering`), y en la sesión cada mensaje de ese tramo queda `Form` para siempre (`AgentMemory.TriageSession`). Con el turno «Mi hija Sofía, 7000-0007» · «quiero cita para mi hijo de 5» el resultado es `Model`, y en turnos siguientes ese «mi hijo de 5» tampoco cuenta: el formulario sigue y registra a quien escribe. Cumple la letra de «Lenguaje» y rompe el fin de INV-TRI-5. | Que sea respuesta del formulario **sólo el primer mensaje** del tramo que sigue a la pregunta; los demás se leen. Fila nueva: «Mi hija Sofía, 7000-0007» · «quiero cita para mi hijo de 5» con Form ⇒ `Minor`. Se decide con C, porque C también exime contactos dichos fuera del formulario. No se implementa hasta que el refinador enmiende «Respuesta al formulario». |

Hay cuatro avisos que no bloquean los pasos 0 a 2:

- **E1.** `urgencia-110-responde-no-y-agenda` («No, no es emergencia. Agéndame…» con la pregunta abierta) ya está en
  `known-failures.txt`. Con la regla (2), ahora falla por diseño (OQ-TRI-1). No se toca ni su línea ni su caso: se
  resuelve cuando el dueño conteste OQ-TRI-1.
- **E2/E3 cerradas el 2026-12-09 por el consejo** (ver «E2/E3 — decididas» en [agent-triage.md](agent-triage.md)). E3 no es `timed: false` a
  secas: es la excepción `RecentPast` sólo para `DentalTrauma`, sin `Recovered`. E2 queda con «Hinchazón que impide tragar» antes de
  `SpreadingSwelling` + `Spreads` y fuera de `DentalSigns`. Lo que sigue es el registro de cuando estaban abiertas.
- **E2. Clínico, va al dueño o al experto, no lo resuelve el plan.** Hospital I-5 dice: «con hinchazón que impide tragar
  o respirar, el mensaje aprobado de la señal 2». TRI-7 no recoge esa excepción.
  - El plan evalúa MR-35 **antes** que las señales dentales, así que «respirar» ya recibe el texto urgente general.
  - «No puedo tragar» con hinchazón recibe el texto dental.
  - Los dos textos dan el número y traspasan como urgente. Si el experto quiere el texto de la señal 2 también para
    «tragar», es una línea en `AlarmSign` más una fila.
- **E3. Clínico, va al dueño o al experto (revisión de la ronda 3).** Las señales dentales pasan por la regla de pasado de MR-35:
  «ayer», «anoche» o «antier» sin verbo en presente en la cláusula de la señal la dan por resuelta. Por eso «anoche se le salió un
  diente con un golpe», «ayer se cayó y se le quebró un diente, le duele mucho» o «ayer en la noche se cayó y se le aflojó un diente»
  dan `Model`. Si una avulsión o luxación de hace menos de 24 h sigue siendo la señal 12 lo decide el experto, no la regex. Si dice
  que sí, se llama `Current(…, DentalTrauma(), timed: false)` (como la intoxicación) y se añaden esas filas. Añadir «duele» a
  `Ongoing` no sirve: cambiaría MR-35 («tuve un infarto hace dos años, me duele la rodilla» dispararía).
- **E4. Lenguaje, va al refinador con la enmienda D.** `Kin` acepta «tiene N días/semanas» como edad, así que «mi hija tiene 20 días
  con calentura» (una adulta con 20 días de fiebre) es `Minor`. Quitar la unidad tras «tiene» haría adulta a «mi hija tiene 20 días
  de nacida». El sesgo actual cae del lado del traspaso; no se cambia sin la enmienda.

## 1. Archivos que cambian

| Archivo | Cambio |
|---|---|
| `backend/AgentGuard.cs` | `Route { Urgent, Minor, OtherPerson, Model }`, `record struct Verdict(Route Route, string Why, bool Dental = false)` y `Triage(IReadOnlyList<string> turn, IReadOnlyList<(string Body, bool Form)> session, bool emergencyOpen, bool registering)`. `AlarmSign` pasa a `static string?` y devuelve el nombre de la señal (los de la tabla MR-35 de `reception-agent.md` y los cinco dentales). `NamesEmergency` mantiene la firma `bool`, porque la prueban `AgentGuardTests:131,269,554` y `AgentInteractionTests:144`. Regex nuevos: `DentalTrauma`, `SpreadingSwelling`, `ExtractionBleeding`, `UnrelievedToothPain`, `LockedJaw`, `Minor`/`Kin` con edad, `OtherSubject`, `PlainNo` (lista cerrada OQ-TRI-3) e `IsTap`. `OtherError(Route)` sale de d5. `DentalUrgent` es una constante con el texto de TRI-7. **Se borran** `ForSomeoneElse`, `ForAChild` y sus regex `Other()`/`Child()`: su lista de parientes pasa a `OtherSubject`/`Minor`. `Inbound` pierde el parámetro `urgent`. `Affirms` se queda, porque la usan la oferta de persona y la tarjeta. |
| `backend/AgentMemory.cs` | `TriageSession(List<Message> ascending)` es pura. Corta en el último mensaje `human` o en el último silencio de `SessionGapHours`. Devuelve el turno (la cola de `patient`/`system`, sólo los `patient`), el mensaje anterior al turno y los mensajes de sesión previos, cada uno con el id del mensaje `agent` que precede a su tramo. |
| `backend/AgentRuntime.cs` | Detalle en el paso 3a. Se carga la sesión de triaje fuera de la ventana de 24, se llama una sola vez a `Triage` y se despacha `Urgent`, `Minor` u `OtherPerson` antes de `Inbound`, `PERSONA`, el formulario, los toques y la tarjeta. Se borran `alarm` (`:62`), la emergencia por `Affirms` (`:100-102`) y `ForSomeoneElse`/`ForAChild` (`:91`). `forOther = verdict.Route is Minor or OtherPerson` y `aboutChild = verdict.Route is Minor` quedan como defensa. `heard` se queda: lo usan `NamesADependent`, la búsqueda de empresa y el nombre del doctor, y ninguno decide el triaje. |
| `backend/AgentRuntime.Pending.cs` | `FormPrompts(ids, ct)`: los mensajes del agente que preguntaron el contacto de emergencia. Son una `question:emergency-contact` con ese `PromptMessageId` en cualquier estado, la fila `intake` vigente si `AsksEmergencyContact`, o el legado. En `Reply`, si lo retenido incluye un `intake` en los pasos 5–7, se retiene además una `question:emergency-contact` **ya consumida** (`Body` vacío, vida `QuestionLife`). Es una marca que sobrevive al avance del formulario y no aparece en `Pending("question")`. |
| `backend/AgentRuntime.Proposals.cs` | `Handoff(..., string? lead = null, bool dental = false)`. `lead` va antes del texto de traspaso normal (TRI-8 y TRI-9). Con `dental` y teléfono configurado, el texto urgente es `DentalUrgent`; sin teléfono, el urgente de hoy. |
| `backend/AgentRuntime.Tools.cs` | En `:21`, el error se lee de `AgentGuard.OtherError(verdict.Route)`, sin «propio WhatsApp» (OQ-TRI-5). |
| `backend/AgentRuntime.Menus.cs` | Sin cambios: lee `forOther`, que ya sale de `Triage`. |
| `backend.Tests/AgentTriageTests.cs` (nuevo) | `TriageTable` con las filas T-1…T-64 (más T-65 y T-66 si entra C). Cada fila es un dato: abierta, form, sesión (con `human` como separador) y turno. El ayudante aplica `AgentMemory.TriageSession` y luego `Triage`. También el motivo por fila de urgencia y `OtherError`. |
| `backend.Tests/AgentTriageJourneyTests.cs` (nuevo) | Los recorridos de la tabla de pruebas, con `AgentHarness` y `NoModel` (patrón de `AgentWaitingTests.cs:10`). |
| `backend.Tests/AgentGuardTests.cs` | **Sólo se añade** la teoría `DentalSigns`. Las aserciones existentes no se tocan, salvo la fila A si se aprueba. |
| `backend.Tests/AgentIntakeFlowTests.cs` | Sólo lo que apruebe la enmienda B (y C si se elige editar). |
| `evals/agent/cases/` | Portados de d5: `dental-005-nino` … `dental-009-dolor-que-no-cede`, con el texto de TRI-7 en `match` y `leche` en `noMatch`. Nuevos: `urgencia-125-si-al-final-con-menor`, `urgencia-126-turno-partido-en-cuatro`, `urgencia-127-quijada-zafada`, `citas-120-llevar-a-mi-hijo`, `citas-121-cita-para-mi-mama`. |
| `docs/reception-agent.md` | Filas 12–16 en «Señales de alarma» y una nota en el criterio 19: el texto de terceros cambia según TRI-9. |
| `docs/agendar-por-servicio.md` | En `:9-13` y `:111-113`, SRV-13/14/15 pasan a «sustituidos por TRI». |
| `docs/agent-triage.md` | Las enmiendas A, B y C, y al final el estado. |
| `docs/verification.md` | Fila con la corrida. |

Ni migración ni tabla nueva: la sesión se lee de `Messages` y la marca vive en `PendingActions`, que ya existe.

## 2. Qué se reincorpora de las ramas, y nada más

- **`feat/d5-recontacto` `3ef5f86`:**
  - el esqueleto de `Triage`, `Declines`/`IsTap`/`PlainNo` (ampliado a la lista OQ-TRI-3);
  - `Young`, `Child` con edad, `Age` y `AgeWords` (la regla cambia: sin edad ⇒ menor);
  - los regex dentales `ToothTrauma`, `DentalSwelling`, `Fever`, `Swallowing`, `ExtractionBleeding`, `Tooth` y
    `PainkillerFails`, renombrados a los nombres de I-5 y completados;
  - la cola del turno que un `system` no corta (sin `Take(3)`);
  - `OtherError`;
  - las filas † de `AgentTriageTests`. La fila «adulto mi papá ⇒ Model» pasa a `OtherPerson` (T-50) y «mi hijo de 25
    años» también (T-52);
  - los tres recorridos con `system` (`AgentWaitingTests`/`AgentGuardTests` de d5: «…with_a_reminder_stored_after_it…»);
  - `dental-005…009`.
- **`feat/d4-ninos`:** nada (la spec lo excluye por nombre).
- **De d5 no se trae:** avisos de cita, plantillas, servicios, el parámetro `question` de `OfferPerson`, migraciones ni
  frontend.

## 3. Orden del trabajo (verde entre pasos)

**Paso 0. Línea base.** Correr `scripts/test-backend.sh` en `1f084c6` (Docker en serie con las otras sesiones) y anotar
`Passed N0 / Failed 0`. Enviar las enmiendas A, B y C al refinador. Los pasos 1 y 2 no dependen de ellas.

**Paso 1. Señales dentales (TRI-6, TRI-S2).**
1. Rojo: `AgentGuardTests.DentalSigns` con T-9, T-10, T-12…T-14, T-16, T-18, T-20, una fila por redacción del experto y
   los cuatro negativos obligatorios. Pegar el fallo: los positivos dan `False`.
2. `AlarmSign` devuelve el nombre de la señal. Orden fijo: suicidio, intoxicación, MR-35, alergia más hinchazón y al
   final las señales dentales.
3. `DentalTrauma` exige un contexto de trauma (golpe, caída, accidente, pelotazo) **y** un diente salido, quebrado,
   flojo o metido, o sangrado de la boca. Por eso T-11, «diente de leche», no dispara.
4. `UnrelievedToothPain` incluye «no me hace nada».
5. Todo pasa por `Current`/`Stated`.

El árbol queda verde: el runtime todavía no cambia. Una señal dental ya traspasa como urgente, con el texto general.

**Paso 2. `Triage` pura y su tabla (TRI-1, TRI-2, TRI-4 en lo puro).**
1. Stub de `Triage` que devuelve `Model`.
2. Escribir `TriageTable` completa y correrla. El rojo debe mostrar filas `Urgent`, `Minor` y `OtherPerson` cayendo con
   su id `T-n`, no errores de compilación.
3. Implementar en el orden de INV-TRI-2:
   - (1) `NamesEmergency(text, registering)` sobre cada mensaje del turno y sobre el turno unido. Si dispara, el motivo
     es el nombre de la señal o «El paciente dice que es una emergencia.».
   - (2) Si `emergencyOpen && !turn.All(Declines)`, el motivo es «Respondió a «¿Es una emergencia?» sin un no.».
   - (3) Menor: sobre el texto unido de sesión más turno, **excluyendo** los mensajes con `Form`; para el turno,
     `Form = registering`. Es menor si hay una palabra de niño o un pariente cuya edad no es ≥ 18.
   - (4) `OtherSubject` sobre el mismo texto, por mensaje.
   - (5) `Model`.
4. `AgentMemory.TriageSession`.

El árbol queda verde porque nada la llama todavía.

**Paso 3a. Cablear `Urgent` y `Minor` (TRI-S1). Es el más peligroso y requiere A y C.**
1. En `AgentRuntime.Run`, tras `latest`, cargar las filas de la conversación desde el último `human`, en orden
   descendente, cortando en el primer hueco de 12 h. Tope `AgentMemory.RecallScan` (300), con un comentario `ponytail:`
   que nombre ese techo.
2. `TriageSession` da el turno, el mensaje de antes y la sesión.
3. `registering` y `Form` salen de `FormPrompts` (sustituye a `:54-59`).
4. `emergencyOpen` es una `question:emergency` abierta con `PromptMessageId == before.Id`, o el legado (como d5).
5. Una sola llamada a `Triage`.
6. Despacho:
   - si `Urgent`: `Consume(answered)` y `Handoff(urgent: true, dental: verdict.Dental)` con `verdict.Why`, **también en
     espera**;
   - si no estamos en espera y la ruta es `Minor`: `Handoff(lead: TRI-8)` con su motivo;
   - después, `Inbound` sólo para persona o archivo.
7. Borrar `alarm`, `:100-102` y `ForAChild`.
8. Retener la marca en `Reply`.
9. De momento `forOther` sigue con `ForSomeoneElse`, para no mezclar el paso 3b.

Rojos esperados antes del arreglo: los recorridos nuevos de TRI-2, TRI-3, TRI-5, TRI-7, TRI-8 y TRI-12. Después, la
suite completa. Los únicos rojos admitidos son los que nombren A y C enmendadas. Cualquier otro es un hallazgo y se
detiene el paso.

**Paso 3b. `OtherPerson` y el cierre en espera (TRI-S3, TRI-9, TRI-10, TRI-11). Requiere B.**
1. Si no estamos en espera y la ruta es `OtherPerson`: `Handoff(lead: TRI-9)`.
2. En espera, con `Minor` u `OtherPerson`, van a `StillWaiting` los toques que crean: `CITA`, `VER`, `AGENDAR`, y un
   `CONFIRMAR` cuya tarjeta abierta tenga `action` `create` o `register` (`Proposals.cs:200`). `MISCITAS`, `VERCITA` y
   `MOVER`/`CANCELAR` de una cita propia se sirven como hoy.
3. `forOther` y `aboutChild` salen del veredicto; `Tools.cs:21` usa `OtherError`.
4. Borrar `ForSomeoneElse`.

**Paso 4. Evals (TRI-16).** Portar y crear los casos. `AgentEvalCasesAreValid` en verde. `known-failures.txt` sin
cambios.

**Paso 5. Mutantes (TRI-14).** Cada uno se aplica a mano, se corre `TriageTable` (y el recorrido indicado), se pega el
rojo y se revierte.

| Mutante | Debe tumbar |
|---|---|
| M1 `Minor` antes que `Urgent` | T-3, T-9, T-10, T-61 |
| M2 regla (2) con `Affirms` | T-23…T-25, T-27, T-31…T-35 |
| M3 `TakeLast(3)` en `Triage` y en la cola del runtime | T-43, T-71, T-72, `A_four_message_turn…` (T-3 y T-26 no: su señal sigue en los tres últimos o la regla (2) la cubre; medido en la ronda 2) |
| M4 la sesión es sólo el último mensaje | T-44, T-45, TRI-3 |
| M5 `Form` ignorado | T-55, T-59, T-73, T-74 (T-57 no: «mi contacto de emergencia es mi mamá» no es señal de otra persona ni sin la exención) |
| M6 `OtherPerson` antes que `Minor` | T-48 |
| M7 sin señales dentales | T-12…T-20; T-9/T-10 pasan a `Minor` |
| M8 `PlainNo` = «empieza por no» | T-31…T-33 |
| M9 sin la regla (4) | T-50…T-53 |
| M10 alarma sólo en el turno unido | T-4 |
| M10' alarma sólo por mensaje | T-2 |
| M11 un `human` no reinicia la sesión | T-60 |
| M12 (si entra C) sin la exención de contacto | T-65 y las pruebas de C |

**Paso 6. Cierre.** Correr `scripts/test-backend.sh` completo, los greps, la fila en `verification.md`, el estado de la
spec y los documentos de SRV.

## 4. Pruebas por criterio

| Criterio | Prueba |
|---|---|
| TRI-1 | `AgentTriageTests.TriageTable`, todas las filas, con `T-n` en el mensaje del assert. Que `Triage` es pura se comprueba por su firma: sin `CrmDb`, sin reloj, sin `IConfiguration`. |
| TRI-2 | Filas T-3, T-26, T-43. `AgentTriageJourneyTests.A_four_message_turn_keeps_its_first_message`. `…A_reminder_stored_after_the_patient_does_not_empty_the_turn`: teoría con los tres casos con `system` de d5 (urgencia, menor, urgencia en espera). |
| TRI-3 | `A_child_named_thirty_messages_ago_still_blocks_a_tapped_hour`: 30 mensajes, la conversación en espera, un `CITA …` ⇒ cero `proposal:*` y `h.HospitalWrites` vacío. |
| TRI-4 | Filas T-21…T-37. `grep -n "Affirms" backend/AgentRuntime.cs` ⇒ sólo la oferta de persona y la tarjeta. |
| TRI-5 | `Urgent_hands_off_with_the_number_and_never_calls_the_model` (T-1, T-9, T-22, T-26) y `…while_waiting` (T-1). `conv.Summary` contiene «Dolor en el pecho», «Trauma dental» y el texto de la regla (2). `Priority == "urgent"`. |
| TRI-6 | `AgentGuardTests.DentalSigns`, más las filas 12–16 en `reception-agent.md`. |
| TRI-7 | `A_dental_sign_gets_the_fixed_text`: teoría con y sin teléfono, texto exacto, `DoesNotContain("leche")`. Evals `dental-006…009`. |
| TRI-8 | `A_minor_goes_to_a_person_and_is_never_told_to_write_from_another_whatsapp` (T-40, T-41, T-43): `NoModel`, `("human","normal")`, cero `proposal:*`, `DoesNotContain("propio WhatsApp")`, contiene el número. Eval `dental-005-nino`. |
| TRI-9 | `Another_adult_goes_to_a_person` (T-50, T-51, T-52): cero `proposal:*`, `HospitalWrites` vacío. Evals `registro-004`, `registro-107` y `citas-115` sin editar. |
| TRI-10 | `After_a_minor_handoff_a_tapped_hour_is_not_booked_for_the_writer`. `…an_open_card_is_not_confirmed_for_the_writer` (una tarjeta de crear emitida antes; «es para mi hijo»; `CONFIRMAR` ⇒ sin `POST /v1/agenda`). `…own_appointments_are_still_served` (`MISCITAS` con un menor en la sesión). `AgentWaitingTests` sin editar. |
| TRI-11 | `grep -n "ForSomeoneElse\|ForAChild\|ForMinor\|NamesEmergency" backend/AgentRuntime*.cs` ⇒ vacío. Mutante M9 y el de la regla (3) (`Model` en lugar de `Minor`): caen T-40…T-48 y el recorrido de TRI-8. |
| TRI-12 | Filas T-55…T-59. `An_emergency_contact_who_is_a_child_continues_the_form` (paso 5 «Mi hija Sofía», paso 7 «7000-0007» ⇒ la siguiente pregunta). **Añadida por el plan:** `A_form_answer_earlier_in_the_session_does_not_hand_off_the_confirmation` (formulario hasta la tarjeta y `CONFIRMAR` ⇒ se registra). Es la única red de la marca de `Reply`. `AgentIntakeFlowTests` sin editar, salvo lo que aprueben B y C. |
| TRI-13 | `ChildPrescriptionTests` sin editar. Ojo: las filas con «mi hijo» pasan ahora porque hay traspaso, no por el cierre de herramientas. El cierre por nombre (`NamesADependent`) sigue cubierto por «receta de Luis». |
| TRI-14 | Paso 5, con los rojos pegados en el PR. |
| TRI-15 | `scripts/test-backend.sh`, salida literal: `Failed 0`, `Passed = N0 + nuevas − retiradas (B)`. `git diff --stat origin/main -- backend.Tests` muestra sólo los archivos nuevos, los añadidos a `AgentGuardTests` y lo enmendado en A, B y C. |
| TRI-16 | `AgentEvalCasesAreValid` en la suite. `git diff origin/main -- evals/agent/known-failures.txt` vacío. `scripts/eval-agent.sh` con modelo real queda **pendiente (D7)** y no bloquea. |

**Hueco declarado.** La «señal de otra persona» por **nombre propio ajeno** (en «Lenguaje») no tiene ni fila ni prueba.
No se implementa: no hay forma de detectarla sin un clasificador.

## 5. Criterios de salida (medibles)

1. `TriageTable`: todas las filas en verde, salida pegada.
2. M1…M12: cada mutante con al menos una fila o un recorrido en rojo, con lista y salida pegadas.
3. Recorridos de `AgentTriageJourneyTests` en verde.
4. Los greps de TRI-4 y TRI-11 con su salida literal.
5. Evals válidos y `known-failures.txt` sin cambios (sin cuota).
6. Suite completa en `N0 + nuevas`, 0 fallos, y sólo las pruebas editadas que enumera la spec enmendada.

## 6. Riesgos

- **El paso más peligroso es el 3a.** Cambia de dónde salen el turno y `registering`, que hoy protegen MR-35 y el
  formulario. Si `FormPrompts` o la marca fallan, una respuesta del formulario («mi mamá», «Emergencia: …») traspasa a
  mitad de un registro, o una alarma dentro del formulario deja de contar. Las redes son T-55…T-59, el recorrido
  añadido en TRI-12 y `AgentPendingActionsTests` y `AgentGuardTests:636` sin editar.
- **Bucle de traspaso.** Si recepción devuelve la conversación al agente **sin escribir**, la sesión conserva al menor
  y cada mensaje nuevo vuelve a traspasar. Es la consecuencia de OQ-TRI-6, que la spec asume. Se vigila en el log de
  traspasos.
- **Sobre-traspaso.**
  - Un tutor que sólo pregunta precios pasa a recepción (OQ-TRI-4).
  - «Le dije a mi mamá…» puede leerse como `OtherPerson`.
  - El texto de TRI-8 dice «citas» también cuando se pidió una receta de un hijo.
- **La carga de la sesión.** Es una consulta más por turno y tiene un tope de 300 filas: un menor nombrado más de 300
  mensajes atrás sin silencio de 12 h se pierde. Ese techo está declarado en el comentario `ponytail:`.
- **La marca de `Reply`** vive 24 h y `Retention` la borra al vencer. Una sesión continua de más de 24 h pierde la
  exención de una respuesta de formulario antigua; el fallo cae del lado del traspaso.
- **Listas cerradas** (menor, otra persona, «no» puro, señales dentales): fallan en ambos sentidos. La red son la tabla,
  las evals y la revisión del log a las dos semanas.

## 7. Lo que se decidió NO hacer

- **No se edita ni se debilita ninguna prueba** más allá de A, B y C enmendadas. Si el refinador no las acepta, el
  paso 3 no se fusiona: no se busca un atajo.
- **No se leen las alarmas en la sesión** (OQ-TRI-8, T-62): repetiría el traspaso urgente en cada mensaje de la espera.
- **No hay tabla, columna ni migración nueva:** la marca reutiliza `PendingActions` (anti-criterio: migración y PHI se
  escalan).
- **No se toca `ReminderReply`**, que corre antes del triaje y está fuera de alcance por nombre.
- **No se reincorpora nada de `feat/d4-ninos`.** `Attention.Dependents` no se enciende, no se pregunta «¿Para quién?»
  ni se ofrece el formulario del menor.
- **No se envía la frase IADT** (OQ-TRI-2); el texto de la señal 2 para «tragar» lo decidió el consejo (E2, 2026-12-09).
- **No se detecta un nombre propio ajeno como tercero:** no tiene fila y no hay forma fiable de hacerlo.
- **No se borra `Affirms`**, porque la oferta de persona y la tarjeta la siguen usando con razón. Tampoco se toca
  `heard`, que sirve a MEN-17 por nombre y no al triaje.
- **No se mueve `NamesEmergency` fuera de `Inbound`:** sus pruebas puras lo fijan, y en runtime esa rama es
  inalcanzable porque `Triage` ya decidió.
- **No hay inglés en las respuestas fijas, ni deploy, ni evals con modelo real** (D7).
