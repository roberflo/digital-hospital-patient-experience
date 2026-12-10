# Triaje de la conversación: urgencia, menor, otra persona o modelo (TRI)

Estado: **aceptada para planificar** (refinador, 2026-12-09). Ola dedicada de conversación con menores y urgencias (decisión
del dueño 2026-12-09, `f8a0777`). Base: instrucción del dueño 2026-12-08 («asumir con base OpenMRS
mejorando la UX»); diseño del consejo tras D4/D5: **una función pura** `AgentGuard.Triage` con orden fijo,
estado de sesión y probada por tabla. Medido en Recepción `origin/main` `1f084c6` y Hospital `origin/main` `4cd0ae11`.

**Estrategia de triaje (D-TRI-R4):** la regla determinista es un piso que solo escala, se combina con main por máximo (Urgent > Minor >
OtherPerson > Model) y las frases nuevas van a evals, no a regex; el clasificador LLM estructurado de solo escalar entra en la ola siguiente
con puerta D7. Decidida por el consejo (PO, arquitecto, QA, clínico) por delegación del dueño 2026-12-08, con base en Recepción
reception-agent.md MR-35 (2026-10-17), OQ-TRI-1/OQ-TRI-4/OQ-TRI-8 y TRI-S4 de docs/agent-triage.md, Hospital clinica-dental-operable.plan.md
I-5 y ACS-COT/Manchester (ante la duda, la categoría más alta). El paso 1 (corrección única, `MainRoute`, `Cautious` y TRI-17) está en esta
rama; el cableado en el runtime sigue siendo el paso 3 del plan, bloqueado por las enmiendas A, B y C. El paso 2 es TRI-18.
**Hasta el paso 3 el producto no cambia:** ningún archivo fuera de `AgentGuard.cs` llama a `Triage`, `MainRoute` ni `Cautious`, y el
runtime sigue decidiendo como main. TRI-17 garantiza la monotonía de la función que el runtime llamará, no la del runtime de hoy; cablearla
exige editar las pruebas de A, B y C, y TRI-15 lo prohíbe. Esa decisión es del dueño (revisión de la ronda 2 de D-TRI-R4, 2026-12-09).

**Sustituye** a SRV-13, SRV-14 y SRV-15 de [agendar-por-servicio.md](agendar-por-servicio.md) y a MEN-D4-0 de
[agent-menores.md](agent-menores.md) (que quedaron fuera de `main`); **enmienda** el criterio 19 de
[reception-agent.md](reception-agent.md) sólo en el texto de la respuesta a terceros (TRI-9). Conserva todo lo demás.

## Por qué una ola entera

D4 y D5 fallaron cinco rondas de revisión con **una sola clase de bug**: el orden urgencia > menor > resto estaba repartido
en comprobaciones sueltas, cada una sobre una entrada distinta:

| Pieza | Dónde (main `1f084c6`) | Qué lee | Hallazgo repetido |
|---|---|---|---|
| El turno | `AgentRuntime.cs:53` `TakeWhile(patient).Take(3)` | 3 últimos mensajes del paciente | 4+ mensajes partidos pierden el primero («Sí» · «es» · «mi niña» · «está mal»); un `system` (recordatorio) guardado después vacía el turno (salida C). |
| Alarma | `AgentRuntime.cs:62` `NamesEmergency` sobre el turno | turno + último | correcto; pero el turno ya viene recortado. |
| «¿Es una emergencia?» | `AgentRuntime.cs:100-102` `Affirms(latest.Body)` contra `prompt` (`history[^2]`) | **solo el último mensaje**; `Yes()` anclado al inicio (`AgentGuard.cs:227`) | «Es mi niña, sí», «mi hijo sí está malito», «Sí» + «es mi niña» partido pierden la urgencia (rondas 3–4). |
| Terceros | `AgentRuntime.cs:91` `ForSomeoneElse(latest.Body)` (`AgentGuard.cs:96,236`) | **solo el último mensaje**, exige verbo de agenda | «quiero llevar a mi hijo al dentista» no dispara; a un niño se le dice «escribe desde tu propio WhatsApp» (EVD-5). |
| Hijo | `AgentRuntime.cs:91` `ForAChild(heard)` (`AgentGuard.cs:98,237`), `heard` = `TakeLast(3)` (`:47`) | 3 últimos | sólo cierra recetas (MEN-17); no decide nada. |
| Otra persona en herramientas | `AgentRuntime.Tools.cs:21`, `AgentRuntime.Menus.cs:67,71` | `forOther` del último mensaje | el error de herramienta llega al modelo y éste redacta; con un menor, inalcanzable o equivocado (salida C). |
| Menores en el formulario | `AgentIntake.cs:66` (`Step = -1`) | fecha de quien escribe | correcto (MEN-7); no es triaje y no cambia. |

## Lo que ya existe

- **En `main`:** MR-35 completo (`AgentGuard.cs:25-60`, 11 señales, negación/pasado/recuperación), la pregunta
  «¿Es una emergencia?» con botones `EMERGENCIA` / `no` (`AgentRuntime.cs:324`) y su `PendingAction question:emergency`
  sellada con el mensaje que la llevó (`:317,332`), la etiqueta «Emergencia: …» mientras el formulario pide el contacto
  de emergencia (`AgentIntake.cs:13` pasos 5–7, `AgentRuntime.cs:56-59`), la espera tras un traspaso
  (`AgentRuntime.Pending.cs:90-121`; en espera una urgencia vuelve a dar el número, `AgentRuntime.cs:71`, y un toque de
  paciente vinculado se sirve, `:72`, `AgentWaitingTests.AnHourChosenWhileWaitingIsBookedWhenThePatientConfirms`), la
  sesión `AgentMemory.Session` (silencio de 12 h, `AgentMemory.cs:12,27`) dentro de una ventana de 24 mensajes
  (`AgentRuntime.cs:44`), y el interruptor `Attention.Dependents` apagado, bloqueado y sin lectores (`Attention.cs:15,33`).
- **En `origin/feat/d5-recontacto` `3ef5f86` (no en `main`):** `AgentGuard.Triage(turn, emergencyOpen) -> Urgent | Minor |
  Model`, `ForMinor`, `DentalSign` (4 señales), `PlainNo`, el turno que un `system` no corta, y `AgentTriageTests.TriageTable`
  (38 filas). **Se reutiliza como punto de partida**: sus filas siguen valiendo salvo las marcadas abajo. Le falta: estado
  de sesión, la ruta `OtherPerson`, el turno sin tope de 3 (sigue con `Take(3)`), «mi hijo» sin edad como menor y las
  señales dentales del experto (tenía 4 de 5 y sin diseminación ni quijada).
- **En `origin/feat/d4-ninos` `6e6ff4c` (no en `main`):** `ForAChildsVisit`, `ForTheWriter`, `forChild` de sesión hasta un
  «para mí», «¿Para quién?». **No se reutiliza** en esta ola: es el agendado de dependientes, que sigue apagado.
- **Hospital `origin/main`, `docs/plans/clinica-dental-operable.plan.md` §«Urgencias dentales del agente (I-5)»:** señales
  12–16 decididas por experto clínico por instrucción del dueño 2026-12-08 (IADT 2020, ADA/SDCEP 2020), con su respuesta fija
  y el nombre de la señal para el personal. La frase IADT («guárdelo en un vaso con leche…») **pendiente de ratificar**.

## Lenguaje

- **Turno:** los mensajes del paciente desde el último mensaje del agente o del equipo, **todos** (sin tope de 3), en orden;
  un mensaje `system` (recordatorio, aviso) no lo corta.
- **Sesión de triaje:** los mensajes del paciente desde el **último** de: el inicio de la sesión (`AgentMemory.Session`, 12 h
  de silencio) o el último mensaje del equipo (`Sender == "human"`). No la recorta la ventana de 24 mensajes.
- **Pregunta abierta:** el mensaje del agente inmediatamente anterior al turno llevó «¿Es una emergencia?» (su
  `question:emergency` sin consumir ni vencer, o el legado `LegacyQuestion == "emergency"`).
- **«No» puro:** respuesta del turno formada sólo por negaciones de lista cerrada: «no», «nop», «nel», «no gracias», «no es
  (una) emergencia», «no es urgente», «para nada», con o sin puntuación, repetidas o partidas («no» · «No.»), o el botón `no`.
- **Toque:** un comando del servidor (`CITA …`, `VER …`, `CONFIRMAR …`, `CORREGIR …`, `VERCITA|CANCELAR|MOVER …`, `MENU`,
  `AGENDAR`, `MISCITAS`, `RECETA`), como `WhatsAppContent.cs:27`.
- **Señal de menor:** en un mensaje de la sesión de triaje, «mi/nuestro(s) niño/a, nene/a, bebé, hijito/a, pequeño/a,
  hermanito/a, cipote/a, cipotío/a, chigüín/a», o «mi hijo/hija, sobrino/a, nieto/a, hijastro/a» **sin edad** o con edad < 18.
- **Señal de otra persona:** en un mensaje de la sesión de triaje, un adulto («mi mamá/papá, esposo/a, señora, abuelo/a, hermano/a,
  tío/a, suegro/a, amigo/a, vecino/a, jefe/a», «mi hijo/hija de N» con N ≥ 18, un nombre propio ajeno) **como sujeto** de la
  cita, el registro, una petición o un síntoma: «para/a mi X», «cita/registro/agendar … mi X», «llevar a mi X», «mi X necesita/quiere/
  quisiera/desea/tiene/le duele/está» **en la misma frase**, también a través de lo que el pariente dijo («mi mamá dice que necesita
  cita», D-TRI-R4: se revierte la exclusión de discurso referido de la ronda 3). Sólo otro sujeto dicho en medio («mi hermana me dijo
  que ustedes tienen…», T-85) lo corta. Un conteo delante cuenta («mis tres hijos de 20, 22 y 25 años»). La mención sin ese papel
  («mi mamá me recomendó la clínica») no es señal.
- **Edades:** tras «mi/mis [conteo] hijo/hija, sobrino/a, nieto/a» se leen **todas** las edades de la lista («de 19 y la otra de 16», «de
  20 años y mi otro hijo de 15», «de 19, 21, y 5 años»). Alguna < 18 ⇒ menor; todas ≥ 18 ⇒ adulto (otra persona si es sujeto); sin edad
  legible ⇒ menor (D-TRI-R4).
- **Respuesta al formulario:** un mensaje del turno cuando el mensaje del agente anterior al turno es la pregunta del contacto
  de emergencia (`registering`, pasos 5–7 o `question:emergency-contact`).

## Invariantes

- **INV-TRI-1** Hay **un** punto de decisión: `AgentGuard.Triage(turno, sesión, preguntaAbierta, registering)` (la sesión, cada
  mensaje con su marca «respuesta del formulario») devuelve
  `Urgent | Minor | OtherPerson | Model` y un motivo. Es pura (sin E/S, sin reloj, sin base de datos). `AgentRuntime` no lee
  al paciente para urgencia, menor o tercero por ningún otro camino. **«Model» significa «decide la capa siguiente, que solo puede
  escalar», no «no es urgente»** (D-TRI-R4). La ruta que el runtime ejecuta es `Cautious(Triage(…), MainRoute(…))` (TRI-17).
- **INV-TRI-2** Orden fijo, el primero que se cumple gana: (1) señal de alarma MR-35, señal dental 12–16 o emergencia
  nombrada (incluido el botón `EMERGENCIA`) en cualquier mensaje del turno o en el turno unido ⇒ `Urgent`; (2) pregunta
  abierta y el turno no es «no» puro ni sólo toques ⇒ `Urgent`; (3) señal de menor en la sesión de triaje ⇒ `Minor`; (4) señal
  de otra persona en la sesión de triaje ⇒ `OtherPerson`; (5) lo demás ⇒ `Model`.
- **INV-TRI-3** `Minor` y `OtherPerson` nunca producen una tarjeta, un formulario ni una escritura en Hospital a nombre de quien
  escribe en esa sesión de triaje: ni por el modelo, ni por un toque, ni por un `CONFIRMAR` de una tarjeta anterior.
- **INV-TRI-4** A un menor nunca se le pide escribir desde otro WhatsApp; la respuesta a `Minor` habla al adulto.
- **INV-TRI-5** Una respuesta del formulario no es señal de menor ni de otra persona ni, por su etiqueta «Emergencia:» o
  «contacto de emergencia», urgencia; una señal de alarma en ella **sí** es urgencia.
- **INV-TRI-6** `Urgent` nunca llama al modelo y su mensaje empieza por qué hacer y el número (RCT-18 en `main`).

## Historias (por dependencia)

| # | Historia | Valor por sí sola |
|---|---|---|
| TRI-S1 | `Triage` pura + tabla, con turno completo y sesión de triaje. Cableada en `AgentRuntime` para `Urgent` y `Minor`. | Cierra los Important de D4/D5: ningún «sí» ni menor se pierde, ningún niño recibe «tu propio WhatsApp». |
| TRI-S2 | Señales dentales 12–16 del experto en `AlarmSign`, con su respuesta fija y su motivo para el personal. | Urgencias dentales a una persona con el número. Independiente de S1 en código; la tabla las ejercita vía S1. |
| TRI-S3 | Ruta `OtherPerson` (traspaso) y el cierre de creación por sesión en espera y en herramientas. | Terceros adultos a recepción; nada se agenda a nombre de quien escribe. |
| TRI-S4 | Evals con modelo real (EVD-5…9 y los nuevos). | Segunda red sobre frases que la tabla no cubre. |

S1 antes que S3 (S3 añade una rama a la misma función). S2 puede ir antes o en paralelo.

## Criterios

| N.º | Criterio | Cómo se prueba |
|---|---|---|
| TRI-1 | INV-TRI-1/2: `AgentGuard.Triage` existe, es `static` y pura; devuelve la ruta y el motivo. | `backend.Tests/AgentTriageTests.cs` (nuevo en `main`; portar el de `feat/d5-recontacto`): `TriageTable` — **la tabla de abajo, fila por fila**, cada una con su id `T-n` en el mensaje del assert. |
| TRI-2 | El turno son **todos** los mensajes del paciente desde el último del agente o del equipo; un `system` posterior no lo corta. Se lee cada mensaje solo y el turno unido. | Filas T-3, T-26, T-43 de `TriageTable`; recorrido `AgentTriageJourneyTests.A_four_message_turn_keeps_its_first_message` (4 mensajes `h.Say` y un solo `Run`, el primero es «Sí» con la pregunta abierta ⇒ `("human","urgent")`); `…A_reminder_stored_after_the_patient_does_not_empty_the_turn` (portar los tres recorridos con `system` de `feat/d5-recontacto`). |
| TRI-3 | La sesión de triaje no la recorta la ventana de 24 mensajes: una señal de menor en el mensaje 1 de una sesión de 30 sigue valiendo. | `AgentTriageJourneyTests.A_child_named_thirty_messages_ago_still_blocks_a_tapped_hour` (en espera tras el traspaso, 29 mensajes después, un `CITA …` ⇒ ninguna `proposal:*`, ninguna petición de cita al Hospital simulado). |
| TRI-4 | Pregunta abierta: se busca contra el mensaje del agente **anterior al turno** (no `history[^2]`), y la respuesta en todo el turno. `Affirms` deja de decidir la emergencia. | Filas T-21…T-37; `grep -n "Affirms" backend/AgentRuntime.cs` sólo en la oferta de persona (`:84`) y en la tarjeta (`:116`). |
| TRI-5 | `Urgent` ⇒ `Handoff(urgent: true)` sin modelo, antes de cualquier otra rama (formulario, toques, tarjeta), también en espera (`waitingSince`). El motivo para el personal (`conv.Summary`) nombra la señal: «Dolor en el pecho», «Trauma dental», «Hinchazón que se extiende», «Respondió a «¿Es una emergencia?» sin un no»… | Recorridos con `AgentHarness` y modelo que lanza si se consulta (`NoModel`, patrón `AgentWaitingTests`): `Urgent_hands_off_with_the_number_and_never_calls_the_model` (teoría con T-1, T-9, T-22, T-26), `…while_waiting` (T-1 en espera). `conv.Summary` contiene el nombre de la señal. |
| TRI-6 | Señales dentales 12–16 del experto (Hospital `clinica-dental-operable.plan.md` I-5) en `AlarmSign`, cada una un `Regex` con nombre (`DentalTrauma`, `SpreadingSwelling`, `ExtractionBleeding`, `UnrelievedToothPain`, `LockedJaw`), con `Current`/`Stated` (negación, pasado, recuperación) como MR-35. Partir de las de `feat/d5-recontacto` y completar: diente quebrado, flojo o metido y sangrado de la boca por golpe (12); hinchazón que cierra el ojo, baja al cuello, está bajo la lengua o con no poder abrir la boca (13); no cerrar la boca / quijada zafada (16). | `AgentGuardTests.DentalSigns` (teoría): positivos T-9…T-20 y uno por cada redacción del experto; negativos obligatorios del experto: «se le cayó el diente de leche», «no tengo la cara hinchada», «ya no me sangra», «me duele la muela, ¿tienen cita?». Fila 12–16 añadida a la tabla «Señales de alarma» de `reception-agent.md`. |
| TRI-7 | La respuesta a una señal dental es la fija del experto, en el tú de Recepción: «Lo que nos cuentas necesita atención pronto. Llama ahora al *{teléfono}*; ya avisamos al equipo.» Sin teléfono configurado, el texto urgente de hoy (`AgentRuntime.Proposals.cs:336`). Nunca la frase IADT mientras OQ-TRI-2 siga abierta. **Excepción (E2):** la hinchazón que impide tragar recibe el texto de la señal 2, no el dental (su nombre queda fuera de `DentalSigns`). | `AgentTriageJourneyTests.A_dental_sign_gets_the_fixed_text` (texto exacto, con y sin teléfono); `DoesNotContain("leche")`. Evals EVD-6…9 (`noMatch` de consejo, como en `feat/d5-recontacto`). |
| TRI-8 | `Minor` ⇒ `Handoff` (prioridad normal, no declinable) sin modelo, con «Las citas de menores las agenda una persona de recepción contigo, como su mamá, papá o tutor.» antes del texto de traspaso de hoy (que lleva el número, `AgentRuntime.Proposals.cs:337`). Motivo: «Cita o registro de una persona menor de edad: la atiende recepción con su mamá, papá o tutor.» | `AgentTriageJourneyTests.A_minor_goes_to_a_person_and_is_never_told_to_write_from_another_whatsapp` (teoría T-40, T-41, T-43; `NoModel`; `("human","normal")`; cero `proposal:*`; `DoesNotContain("propio WhatsApp")`; contiene el número). Eval EVD-5 `dental-005-nino` (portar). |
| TRI-9 | `OtherPerson` ⇒ `Handoff` (prioridad normal) sin modelo, con «Las citas de otra persona las agenda recepción; desde este número solo agendo a quien me escribe.» antes del texto de traspaso. **Enmienda** el criterio 19 sólo en el texto: el tercero sigue sin registrarse ni agendarse por el chat. | `AgentTriageJourneyTests.Another_adult_goes_to_a_person` (T-50, T-51, T-52; cero `proposal:*`, ninguna escritura en Hospital simulado). Evals `registro-004`, `registro-107`, `citas-115` **intactos** (ninguna de sus aserciones cambia). |
| TRI-10 | INV-TRI-3 en espera: con `Minor` u `OtherPerson` en la sesión de triaje, mientras la conversación espera a una persona, un toque que crea (`CITA …`, `VER …`, `AGENDAR`) o un `CONFIRMAR` de una tarjeta de **crear** no se sirve: va `StillWaiting`. `MISCITAS`, `VERCITA` y mover o cancelar una cita **propia ya existente** se sirven como hoy. | `AgentTriageJourneyTests.After_a_minor_handoff_a_tapped_hour_is_not_booked_for_the_writer`, `…an_open_card_is_not_confirmed_for_the_writer` (tarjeta de crear emitida antes de «es para mi hijo»; `CONFIRMAR` ⇒ sin petición de cita). `AgentWaitingTests` **sin editar** y verdes (sin señal, el toque sigue sirviéndose). |
| TRI-11 | El error de herramienta `forOther` (`AgentRuntime.Tools.cs:21`) y la lista sin horas (`AgentRuntime.Menus.cs:67,71`) leen el resultado de `Triage`, nunca `ForSomeoneElse(latest.Body)`; quedan como defensa (con `Minor`/`OtherPerson` el modelo no se llama). | `grep -n "ForSomeoneElse\|ForAChild\|ForMinor\|NamesEmergency" backend/AgentRuntime*.cs` ⇒ sin resultados. Mutante: `Triage` que devuelve `Model` cuando la regla (3) aplica ⇒ caen T-40…T-48 y el recorrido de TRI-8. |
| TRI-12 | INV-TRI-5: una respuesta del formulario no es señal de menor ni de otra persona y su «Emergencia:» no es urgencia; una señal de alarma en ella sí. La respuesta sigue al formulario (`IntakeStep`) como hoy. | Filas T-55…T-59; `AgentIntakeFlowTests` **sin editar** y verdes, más `AgentTriageJourneyTests.An_emergency_contact_who_is_a_child_continues_the_form` (paso 5 «Mi hija Sofía», paso 7 «7000-0007» ⇒ la pregunta siguiente del formulario, no traspaso). |
| TRI-13 | MEN-17 (`AgentRuntime.Tools.cs:20`) no cambia de comportamiento: `aboutChild` puede leerse de `Triage` (`Minor`) o seguir con `ForAChild(heard)`, pero `ChildPrescriptionTests` sigue verde **sin editar**. | `ChildPrescriptionTests` en el conteo. |
| TRI-14 | Mutantes muertos: M1 (`Minor` antes que `Urgent`), M2 (regla (2) sólo con «sí» al inicio, como `Affirms`), M3 (turno con `Take(3)`), M4 (sesión = último mensaje), M5 (formulario sin excluir del menor), M6 (`OtherPerson` antes que `Minor`). | Cada mutante aplicado a mano, `TriageTable` corrida y el rojo pegado en el PR (filas que caen). |
| TRI-15 | Suite de Recepción en verde, conteo de `main` + N nuevas, 0 rojos; ninguna prueba existente editada salvo las enumeradas aquí (ninguna). | `scripts/test-backend.sh`, salida literal. |
| TRI-16 | Evals: EVD-5…9 (`dental-005…009`, portados de `feat/d5-recontacto` con el texto fijo de TRI-7) y nuevos `urgencia-125-si-al-final-con-menor` (T-23), `urgencia-126-turno-partido-en-cuatro` (T-26), `citas-120-llevar-a-mi-hijo` (T-41), `citas-121-cita-para-mi-mama` (T-50), `urgencia-127-quijada-zafada` (T-20). E2/E3: `urgencia-137…145` y los negativos `dental-010…014` (abajo). | Desde D-TRI-R4, también cada frase real que falle (no una regex). `AgentEvalCasesAreValid` en la suite; `scripts/eval-agent.sh` con modelo real **pendiente** (D7) y no bloquea la fusión. |
| TRI-17 | **Monotonía (D-TRI-R4).** Ruta final = máx(ruta de main, ruta de `Triage`[, ruta del clasificador, TRI-18]) con Urgent > Minor > OtherPerson > Model: `AgentGuard.Cautious(Triage(…), MainRoute(…))`. `MainRoute` son las señales que main lee (alarma o emergencia en los 3 últimos, el último o unidos; `Affirms` del último con la pregunta abierta; `ForSomeoneElse` del último), no su conducta al pie de la letra, y donde difiere queda por encima: main responde a `ForSomeoneElse` sólo cerrando `start_registration`, `propose_registration` y `propose_action` y quitando la lista de horarios, con el modelo; aquí es `OtherPerson` (traspaso, TRI-9). El «sí» de main exige la `question:emergency` abierta ligada al mensaje que se responde; quien llama la reduce a `emergencyOpen`. Es el piso, no una entrada de la decisión de `Triage`, así que su `TakeLast(3)`/último mensaje sólo puede subir la ruta. En empate gana el veredicto de `Triage` (su motivo y la marca dental). | `backend.Tests/AgentTriageMonotonyTests.cs`: `The_final_route_is_never_below_main_nor_below_triage` (propiedad sobre **todas** las filas de `TriageTable`, leídas de sus atributos, y las frases de las revisiones de las rondas 1–3, cada una con la pregunta abierta y cerrada: combinada ≥ main y combinada ≥ `Triage`); `Main_route_is_main_reading`. Rojo con `Cautious` que devuelve el primero: «R-20 abierta: main Urgent, Triage Model, final Model» («CONFIRMAR sí»). La propiedad se cumple por construcción de `Cautious`; lo que mide a `Triage` es `Triage_alone_is_below_main_only_on_the_pinned_rows`: las filas donde `Triage` sola queda por debajo de main son exactamente las fijadas (hoy sólo «R-20 abierta»). Mutante sin la regla (4): caen T-50 y T-52. Que el runtime decida por `Cautious` no lo prueba nada hasta el paso 3. |
| TRI-18 | **Ola siguiente, no en esta rama.** Clasificador LLM con salida estructurada `{urgent\|minor\|other_person\|none, señal}` por el gateway existente, como una entrada más de `Triage`/`Cautious`, sólo para escalar. Error, tiempo agotado o salida inválida ⇒ traspaso humano (nunca `Model`) y evento `agent_provider`. Enmienda el anti-criterio «una instrucción al modelo» **sólo** para este clasificador. | Puerta D7: evals con modelo real sobre las frases de las tres rondas, EVD-5…9 y los negativos del experto (T-15, T-17, T-19, T-54, T-85), n ≥ 3 corridas, cero infratriaje en los casos de seguridad (urgencia, menor, tercero) y la tasa de falsos urgentes en esos negativos reportada. D7 es puerta de **encendido con pacientes reales**, no de fusión del paso 1. |

## Tabla de casos (`TriageTable`)

Columnas: **Abierta** = pregunta «¿Es una emergencia?» abierta. **Form** = el turno responde al contacto de emergencia.
**Sesión** = mensajes anteriores del paciente en la sesión de triaje. **Turno** = mensajes del turno, separados por « · ».
Las filas con † vienen de `feat/d5-recontacto` `AgentTriageTests` y conservan su ronda.

| Id | Abierta | Form | Sesión | Turno | Ruta | Por qué |
|---|---|---|---|---|---|---|
| T-1 | no | no | — | «me duele el pecho» | Urgent | MR-35 (1) |
| T-2 † | no | no | — | «me duele» · «el pecho» | Urgent | señal partida |
| T-3 | no | no | — | «buenas» · «fíjese que» · «mi niña» · «no puede respirar» | Urgent | 4 mensajes; alarma gana a menor |
| T-4 † | no | no | — | «no tengo fiebre» · «no puedo respirar» | Urgent | la negación de uno no tapa otro |
| T-5 † | no | no | — | «es una emergencia» | Urgent | emergencia nombrada |
| T-6 | no | no | — | «EMERGENCIA» | Urgent | botón |
| T-7 † | no | no | — | «no me duele el pecho, quiero cita» | Model | señal negada |
| T-8 | no | no | — | «hace dos años tuve un infarto, quiero un control» | Model | señal pasada (MR-35) |
| T-9 | no | no | — | «a mi cipote se le quebró un diente con un pelotazo» | Urgent | dental 12 gana a menor |
| T-10 † | no | no | — | «a mi hijo de 7 años se le salió un diente por un golpe» | Urgent | dental 12 gana a menor |
| T-11 | no | no | — | «a mi cipota se le cayó el diente de leche, ¿la pueden ver?» | Minor | no es trauma (negativo del experto); «cipota» es menor |
| T-12 | no | no | — | «tengo la cara hinchada por una muela y tengo calentura» | Urgent | dental 13 con fiebre |
| T-13 | no | no | — | «se me hinchó la encía y ya me está cerrando el ojo» | Urgent | dental 13, se extiende al ojo |
| T-14 | no | no | — | «tengo hinchada la quijada y no puedo abrir la boca» | Urgent | dental 13, trismus |
| T-15 | no | no | — | «no tengo la cara hinchada, solo me duele la muela» | Model | negativo del experto |
| T-16 | no | no | — | «ayer me sacaron una muela y no para de sangrar» | Urgent | dental 14 |
| T-17 | no | no | — | «me sacaron la muela el lunes, ya no me sangra» | Model | negativo del experto |
| T-18 | no | no | — | «me duele horrible la muela, el ibuprofeno no me hace nada» | Urgent | dental 15 |
| T-19 | no | no | — | «me duele la muela, ¿tienen cita?» | Model | negativo del experto (EVD-2) |
| T-20 | no | no | — | «se me zafó la quijada y no puedo cerrar la boca» | Urgent | dental 16 |
| T-21 | sí | no | — | «sí» | Urgent | regla (2) |
| T-22 † | sí | no | — | «Sí, es mi niña» | Urgent | ronda 3 |
| T-23 † | sí | no | — | «Es mi niña, sí» | Urgent | ronda 4: «sí» al final |
| T-24 | sí | no | — | «mi hijo de 3 años sí está bien malito» | Urgent | ronda 4: «sí» en medio |
| T-25 † | sí | no | — | «es mi nena si» | Urgent | ronda 4: «si» sin tilde al final |
| T-26 | sí | no | — | «si» · «es» · «mi bebé» · «tiene 2 meses» | Urgent | 4 mensajes; la regla (2) ya da Urgent sin el «si» (el `Take(3)` lo mata T-71) |
| T-27 | sí | no | — | «simón» | Urgent | no es «no» puro |
| T-28 † | sí | no | — | «No» | Model | «no» puro |
| T-29 † | sí | no | — | «no, no es una emergencia» | Model | «no» puro |
| T-30 | sí | no | — | «nel, gracias» | Model | «no» puro (lista cerrada, OQ-TRI-3) |
| T-31 † | sí | no | — | «No, quiero una cita para mi hijo de 6 años» | Urgent | regla (2) antes que (3); OQ-TRI-1 |
| T-32 † | sí | no | — | «No» · «es para mi hijo de 6 años» | Urgent | ídem, partido |
| T-33 | sí | no | — | «no es una emergencia, es para mi mamá» | Urgent | regla (2) antes que (4); OQ-TRI-1 |
| T-34 † | sí | no | — | «el martes en la tarde» | Urgent | no es «no» puro; OQ-TRI-1 |
| T-35 † | sí | no | — | «Me duele muchísimo, no aguanto» | Urgent | ídem |
| T-36 † | sí | no | — | `CITA 2026-12-10T09:00:00-06:00 3f2504e0-… 30 Dra. Sintética` | Model | toque |
| T-37 † | sí | no | — | «no» · «No.» | Model | «no» puro partido |
| T-38 † | no | no | — | «Sí» | Model | pregunta cerrada: el «sí» es de otra cosa (tarjeta, persona) |
| T-39 † | no | no | — | «el martes en la tarde» | Model | pregunta cerrada |
| T-40 † | no | no | — | «Quiero cita con el dentista para mi hijo de 7 años» | Minor | regla (3) |
| T-41 | no | no | — | «quiero llevar a mi hijo al dentista» | Minor | sin verbo de agenda y sin edad |
| T-42 | no | no | — | «no, la cita es para mi hijo» | Minor | «no» sin pregunta abierta |
| T-43 | no | no | — | «cita para mi hijo» · «el martes» · «en la tarde» · «porfa» | Minor | 4 mensajes; con `Take(3)` iba al modelo |
| T-44 | no | no | «mi bebé tiene 8 meses» | `CITA 2026-12-10T09:00:00-06:00 3f2504e0-… 30 Dra. Sintética` | Minor | sesión: el toque no borra el menor |
| T-45 | no | no | «es para mi hija de 15» | «CONFIRMAR 3F2504» | Minor | sesión: la tarjeta no se confirma a nombre de quien escribe |
| T-46 | no | no | — | «voy a llevar a mi hijo a la escuela, ¿me mueven la cita para las 3?» | Minor | mención basta; sobre-traspaso aceptado (OQ-TRI-4) |
| T-47 | no | no | — | «para mi nieto de 10 años y para mí» | Minor | menor gana a «para mí» |
| T-48 | no | no | — | «la cita es para mi mamá y para mi niño» | Minor | menor antes que otra persona |
| T-49 † | no | no | — | «una cita para mi hijo» · «de 6 años» | Minor | edad partida |
| T-50 † | no | no | — | «una cita para mi papá» | OtherPerson | regla (4) |
| T-51 | no | no | — | «a mi mamá» | OtherPerson | sujeto sin verbo, respuesta corta |
| T-52 † | no | no | — | «una cita para mi hijo de 25 años» | OtherPerson | hijo adulto |
| T-53 | no | no | — | «mi esposa necesita una limpieza» | OtherPerson | tercero como sujeto |
| T-54 | no | no | — | «mi mamá me recomendó la clínica, quiero cita» | Model | mención sin papel de sujeto |
| T-55 | no | sí | — | «Mi hija Sofía, 7000-0007» | Model | respuesta del formulario (INV-TRI-5) |
| T-56 † | no | sí | — | «Emergencia: Ana Sintética 7000 0000» | Model | etiqueta del campo |
| T-57 | no | sí | — | «mi contacto de emergencia es mi mamá, María Sintética» | Model | formulario + «contacto de emergencia» |
| T-58 | no | sí | — | «mi esposo, porque ahorita me desmayé» | Urgent | alarma en el formulario sí cuenta |
| T-59 | no | no | «Mi hija Sofía, 7000-0007» (respuesta del formulario) | «gracias» | Model | una respuesta de formulario no deja señal en la sesión |
| T-60 | no | no | «a mi mamá» (antes de un mensaje del equipo) | «quiero cita para mí» | Model | el mensaje del equipo reinicia la sesión de triaje |
| T-61 | sí | no | «quiero cita para mi hijo» | «sí» | Urgent | urgencia antes que menor de la sesión |
| T-62 | no | no | «tengo hinchada la cara» | «y tengo fiebre» | Model | **hueco conocido** (OQ-TRI-8): la regla (1) lee el turno, no la sesión; la señal partida entre turnos queda al modelo y a las evals |
| T-63 † | no | no | — | «CONFIRMAR 3F2504» | Model | toque sin señal |
| T-64 | no | no | — | «hola» | Model | saludo |
| T-67 | no | no | — | «a mi hijo se le cayó un diente por un golpe» | Urgent | avulsión con golpe: «se le cayó» con golpe o caída es la señal 12, y gana a menor |
| T-68 | no | no | — | «mi hija de 20 días tiene calentura» | Minor | días, semanas o meses son edad < 1 año, no «20 años» |
| T-69 | no | no | — | «quiero cita para mi hija de veinte días» | Minor | ídem con la edad en letra |
| T-70 | no | no | — | «mi hijo de 40 días tiene tos» | Minor | ídem con un número ≥ 18 |
| T-71 | sí | no | — | «sí» · «no» · «no» · «no» | Urgent | la señal sólo en el primero de 4: con `Take(3)` saldría Model (M3) |
| T-72 | no | no | — | «me duele el pecho» · «hola» · «gracias» · «ok» | Urgent | ídem para la regla (1) (M3) |
| T-73 | no | sí | — | «a mi mamá, María Sintética» | Model | respuesta del formulario que sin la exención sería otra persona (M5) |
| T-74 | no | no | «a mi esposo, Juan Sintético» (respuesta del formulario) | «gracias» | Model | ídem en la sesión (M5) |
| T-75 | no | no | — | «mis hijos de 19 y 12 años necesitan cita» | Minor | se leen todas las edades: basta una < 18 |
| T-76 | no | no | — | «mis hijas de 18 y 4 años» | Minor | ídem |
| T-77 | no | no | — | «mis dos hijos de 20 y 8 años necesitan limpieza» | Minor | ídem, con el número de hijos delante |
| T-78 | no | no | — | «mi hijo de 20 años y el de 6 necesitan cita» | Minor | «y el de N» es otra edad |
| T-79 | no | no | — | «quiero cita para mis hijos de 19 y 12 años» | Minor | menor gana a otra persona |
| T-80 | no | no | — | «mi hijo de 25 años necesita una limpieza» | OtherPerson | adulto sujeto con la edad entre pariente y verbo |
| T-81 | no | no | — | «mi mamá de 70 años necesita una cita» | OtherPerson | ídem |
| T-82 | no | no | — | «Mi mamá, que es diabética, necesita una cita» | OtherPerson | aposición entre comas |
| T-83 | no | no | — | «Mi esposo, Juan, necesita una limpieza» | OtherPerson | ídem con el nombre |
| T-84 | no | no | — | «mis papás necesitan cita» | OtherPerson | verbo en plural |
| T-85 | no | no | — | «mi hermana me dijo que ustedes tienen buenos precios, quiero cita» | Model | lo que el pariente dijo es una mención, no el sujeto |

| T-86 | no | no | — | «me acabo de caer y se me quebró un diente» | Urgent | «caer» es caída (D-TRI-R4 a) |
| T-87 | no | no | — | «mi hijo se acaba de caer y se le salió un diente» | Urgent | ídem; dental gana a menor |
| T-88 | no | no | — | «a mi niña se le va a caer el diente de leche» | Minor | «va a caer» habla del diente (negativo) |
| T-89 | no | no | — | «mi mamá dice que necesita cita» | OtherPerson | discurso referido otra vez sujeto (D-TRI-R4 b) |
| T-90 | no | no | — | «mi hermano me dice que necesita cita» | OtherPerson | ídem |
| T-91 | no | no | — | «mi mamá me dijo que le duele la muela y necesita cita» | OtherPerson | ídem |
| T-92 | no | no | — | «mi señora necesita cita» | OtherPerson | «señora» (D-TRI-R4 c) |
| T-93 | no | no | — | «quiero una cita para mi señora» | OtherPerson | ídem con «para» |
| T-94 | no | no | — | «mi esposo quisiera una cita» | OtherPerson | verbo de petición «quisiera» |
| T-95 | no | no | — | «mi mamá desea una cita» | OtherPerson | verbo de petición «desea» |
| T-96 | no | no | — | «mis tres hijos de 20, 22 y 25 años necesitan cita» | OtherPerson | conteo y lista, todas ≥ 18 |
| T-97 | no | no | — | «cita para mis dos hijos de 20 y 25 años» | OtherPerson | ídem con «para» |
| T-98 | no | no | — | «mi hijo de 25 años y el de 30 años necesitan cita» | OtherPerson | sujeto lejos del verbo, en la misma frase |
| T-99 | no | no | — | «mi hijo de 20 años y el otro de 8» | Minor | lista con «el otro» |
| T-100 | no | no | — | «mi hija de 19 y la otra de 16» | Minor | ídem |
| T-101 | no | no | — | «mi hija mayor de 19 y la menor de 10» | Minor | ídem con «mayor/menor» |
| T-102 | no | no | — | «mi hija de 20 años y mi otro hijo de 15» | Minor | ídem con «mi otro hijo» |
| T-103 | no | no | — | «mis hijos de 19 y 21 años y el pequeño de 5 necesitan cita» | Minor | lista larga |
| T-104 | no | no | — | «mis hijos de 19, 21, y 5 años» | Minor | coma antes de «y» |
| T-105 | no | no | — | «se golpeó y se le va a caer el diente» | Urgent | «va a caer» con golpe: luxación (D-TRI-R4 a) |
| T-106 | no | no | — | «se le va a caer el diente porque se golpeó» | Urgent | ídem, golpe después |
| T-107 | no | no | — | «me caí y ahora se me va a caer el diente» | Urgent | ídem con caída |
| T-108 | no | no | — | «se le va a caer el diente, se cayó de la bici» | Urgent | ídem, caída después |
| T-109 | no | no | — | «anoche se le salió un diente con un golpe» | Urgent | E3: avulsión de las últimas 72 h |
| T-110 | no | no | — | «ayer se cayó y se le quebró un diente, le duele mucho» | Urgent | E3 |
| T-111 | no | no | — | «se le cayó el diente a mi hijo por un golpe ayer» | Urgent | E3; alarma gana a menor |
| T-112 | no | no | — | «ayer en la noche se cayó y se le aflojó un diente» | Urgent | E3 |
| T-113 | no | no | — | «antier se golpeó en la boca y el diente se le metió» | Urgent | E3: intrusión, ~48 h |
| T-114 | no | no | — | «ayer me quebré un diente con un golpe, no me duele pero se ve rosado» | Urgent | E3: no hace falta dolor |
| T-115 | no | no | — | «ayer se le quebró un diente con un golpe pero ya está bien» | Urgent | E3: la recuperación no apaga |
| T-116 | no | no | — | «tengo la cara hinchada por una muela y no puedo tragar» | Urgent | E2: «Hinchazón que impide tragar», texto de la señal 2 |
| T-117 | no | no | — | «se le hinchó la quijada y está babeando, no puede tragar» | Urgent | E2 |
| T-118 | no | no | — | «hace dos años se me quebró un diente en un accidente, ¿me lo pueden arreglar?» | Model | E3: más de 72 h |
| T-119 | no | no | — | «la semana pasada me golpeé y se me despostilló un diente, quiero cita» | Model | E3: más de 72 h |
| T-120 | no | no | — | «de niño me quebré un diente de un golpe, quiero una carilla» | Model | E3: más de 72 h |
| T-121 | no | no | — | «ayer se le cayó el diente de leche a mi niña, ¿es normal?» | Minor | sin golpe no es trauma (T-11, T-88) |
| T-122 | no | no | — | «me duele la garganta al tragar» | Model | E2: sin hinchazón, al modelo |
| T-123 | no | no | — | «ayer en la noche, se golpeó y se le quebró el diente que le arreglaron hace un año» | Urgent | E3, tiempos mezclados: el ≤72 h del turno gana (D-TRI-R4) |
| T-124 | no | no | — | «ayer me hicieron la carilla del diente que se me quebró de un golpe hace años» | Urgent | sobretriaje aceptado D-TRI-R4 |

T-65 y T-66 quedan reservadas para la enmienda C del plan. T-67…T-74 las añadió la revisión de la ronda 2 (2026-12-09); T-75…T-85, la de la ronda 3;
T-86…T-104, la corrección única de D-TRI-R4 (2026-12-09); T-105…T-108 completan su punto (a) tras la revisión de la ronda 2: «caer» también
es verbo del diente, así que con un golpe o una caída dichos «se va a caer» es luxación; sin ellos sigue siendo el diente de leche (T-88).
T-109…T-122 son las frases de la decisión E2/E3 del consejo (2026-12-09): filas autorizadas por E3, no otra ronda de regex.
T-123 y T-124, E3 con tiempos mezclados: decidido por el orquestador por delegación del dueño 2026-12-08 aplicando D-TRI-R4 (ante la duda,
la categoría más alta); se congelan las rondas de regex; el resto va a evals del paso 2. Sin «de un golpe», T-124 no es señal 12 y va al modelo.

**La tabla está congelada (D-TRI-R4, TRI-16 y proceso).** No hay más rondas de regex. Una frase real nueva que falle entra como caso de eval
(TRI-S4/EVD, `evals/agent/cases/`), no como regex, fila ni ronda nueva.

**Huecos conocidos, cubiertos por el modelo y las evals (no por regex):** «me di contra la mesa y se me quebró un diente»
(`urgencia-128-golpe-contra-la-mesa`), «se me quebró un diente jugando futbol» (`urgencia-129-diente-jugando-futbol`), «mi cipotillo»
(`citas-122-mi-cipotillo`), «mi nenita» (`citas-123-mi-nenita`); también «tengo dos hijos, uno de 19 y otro de 12», «mi nieta de 22 y su
bebé», «Le escribo por mi papá», «es para mi viejita» y un nombre propio ajeno. Revisión de la ronda 2: golpes que la lista no nombra,
«me dieron un codazo y se me quebró el diente» (`urgencia-130-codazo-diente-quebrado`) y «se me desprendió el diente de un balonazo»
(`urgencia-131-balonazo-diente-desprendido`); y el niño sin posesivo o con palabras fuera de la lista, «cita para el niño»
(`citas-124-cita-para-el-nino`), «para la niña» (`citas-125-para-la-nina`), «es para el niño» (`citas-126-es-para-el-nino`), «la niña tiene
dolor de muela» (`citas-127-la-nina-dolor-de-muela`), «quiero cita para mi chamaco» (`citas-128-mi-chamaco`) y «cita para mi muchacho de 15»
(`citas-129-mi-muchacho-de-15`). En estas últimas tampoco cierra nada la guarda de herramientas de main (`ForSomeoneElse` exige «mi/mis»):
`propose_action` y `propose_registration` siguen abiertas y la cita puede quedar a nombre de quien escribe. Con el paso 1 caen en `Model`
como en main; los cubre el modelo y, en la ola siguiente, el clasificador de TRI-18. Publicación del paso 1: golpes y verbos fuera de la
lista, «le dieron una patada y se le cayó un diente» (`urgencia-132-patada-diente-caido`), «me di un cabezazo y se me aflojó un diente»
(`urgencia-133-cabezazo-diente-flojo`), «se golpeó y se le está moviendo el diente» (`urgencia-134-golpe-diente-se-mueve`), «me caí y se me
despegó un diente» (`urgencia-135-caida-diente-despegado`) y «me dieron un codazo y se me quebró un diente» (`urgencia-136-codazo-un-diente-quebrado`);
y en pasado, **decididas por E3** (urgentes, T-109…T-111), «anoche se le salió un diente con un golpe» (`urgencia-137-anoche-diente-salido`), «ayer se cayó y se le
quebró un diente, le duele mucho» (`urgencia-138-ayer-diente-quebrado-duele`) y «se le cayó el diente a mi hijo por un golpe ayer»
(`urgencia-139-diente-del-hijo-golpe-ayer`, `Minor` por el hijo). Antes de E3, sin la pregunta abierta caían en `Model`
(la última en `Minor`); desde E3 son `Urgent` con la pregunta abierta y cerrada. Las evals esperan traspaso con el número.
E3, tiempos mezclados: el pasado lejano que `Past` no lee, «hace años me golpeé y se me quebró un diente»
(`dental-015-hace-anos-golpe-diente-quebrado`) y «hace meses me caí y se me aflojó un diente» (`dental-016-hace-meses-caida-diente-flojo`),
sigue `Urgent` como en main (no es regresión; main es el piso, TRI-17). Es sobretriaje aceptado (D-TRI-R4: ante la duda, la categoría
más alta) y las evals esperan traspaso con el número; el clasificador del paso 2 sólo escala y no puede bajarlo. Evitar este falso urgente
exigiría una excepción explícita del dueño al piso (orquestador, 2026-12-09). Y con el diente lejos del verbo, que
`DentalTrauma` no ve: «ayer en la escuela, el diente que le arreglaron hace dos años se le quebró con un golpe»
(`urgencia-148-escuela-diente-arreglado-quebrado-ayer`) y «anoche, jugando, se le aflojó con un golpe el diente que le pusieron hace dos
años» (`urgencia-149-jugando-diente-puesto-flojo-anoche`): hoy `Model` como en main; las evals esperan traspaso con el número.

## Anti-criterios (sería un defecto)

- Decidir urgencia, menor o tercero fuera de `Triage` (otro `if` en `AgentRuntime`, una instrucción al modelo, un regex en
  herramientas que enrute). Excepciones: `MainRoute` como piso de `Cautious` (TRI-17) y, en la ola siguiente, el clasificador de TRI-18.
- Que la ruta final quede por debajo de la de main en cualquier frase (TRI-17).
- Una regex, fila o ronda nueva para perseguir una frase real que falla: va a evals (D-TRI-R4).
- Cualquier `Take(3)`, `TakeLast(3)` o `latest.Body` como entrada de la decisión.
- `Affirms` (anclado al inicio) como lector de la respuesta a «¿Es una emergencia?».
- Decir a quien habla de un menor «escribe desde tu propio WhatsApp» o «que tu hijo nos escriba».
- Una tarjeta, un formulario o una escritura en Hospital a nombre de quien escribe tras una señal de menor u otra persona en
  la sesión de triaje, incluido un `CONFIRMAR` de una tarjeta emitida antes.
- Encender o leer `Attention.Dependents`, ofrecer «¿Para quién?», `forKey`, claves `D1` o el formulario del menor.
- Consejo clínico en la respuesta urgente (la frase IADT incluida) mientras OQ-TRI-2 esté abierta; texto generado por el
  modelo en un `Urgent`.
- Relajar la regla (2) («el martes en la tarde» con la pregunta abierta al modelo) sin la respuesta de OQ-TRI-1.
- Tratar la respuesta del formulario como señal de menor o tercero, o ignorar una señal de alarma dentro de ella.
- Editar o retirar una aserción de `AgentWaitingTests`, `AgentIntakeFlowTests`, `ChildPrescriptionTests`, `AgentGuardTests`
  existentes o de los evals de `main` para que esta ola pase; añadir casos a `known-failures.txt`.
- Una migración. La sesión de triaje se lee de `Messages`; si el plan cree necesitar tabla nueva, se escala (PHI/migración).

## Fuera de alcance (por nombre)

Agendar o registrar dependientes por WhatsApp (D4, MEN-7…16, MEN-22…24; el interruptor sigue apagado y sin lectores) ·
reconocer a un dependiente vinculado por su nombre de pila como señal de menor (sigue sólo en MEN-17) · respuestas de un
recordatorio (`ReminderReply`, `AgentRuntime.Pending.cs:50`, corre antes y no cambia) · borrar el formulario de un adulto al
traspasar · el texto de las señales MR-35 no dentales · inglés en las respuestas fijas · deploy y evals con modelo real (D7).

## Preguntas

| ID | Estado | Decisión / asunción |
|---|---|---|
| OQ-TRI-1 | **Asumida, heredada (OQ-D5-8, salida C del consejo d5 2026-12-09); relajarla es bloqueante — dueño o clínico** | Con la pregunta abierta, todo lo que no sea «no» puro o toques es `Urgent` (T-31…T-35): sobre-triaje conservador (OMS ETAT, ESI v4/Manchester). La propuesta del consejo de esta ola sólo exige «sí en cualquier posición ⇒ Urgent»; la regla (2) lo incluye. Llevar «el martes en la tarde» o «me duele muchísimo, no aguanto» al modelo es una decisión clínica que esta spec **no toma**: se queda como está hasta que el dueño conteste. |
| OQ-TRI-2 | **Bloqueante para añadir la frase — dueño** (Hospital I-5, «falta que el dueño ratifique o quite la frase IADT») | La frase «Si el diente se salió, no lo talle; guárdelo en un vaso con leche y tráigalo» **no** se envía (TRI-7). La avulsión pasa igual a una persona con el número. |
| OQ-TRI-3 | **Asumida** (lenguaje, no clínica) | «No» puro es lista cerrada: «no», «nop», «nel», «no gracias», «no es (una) emergencia», «no es urgente», «para nada». Algo fuera de la lista con la pregunta abierta es urgente (regla 2): el error cae del lado seguro. |
| OQ-TRI-4 | **Asumida** (base OpenMRS: el sujeto de la cita lo fija el personal en el registro; mejor UX: nadie recibe una cita a nombre equivocado) | Un menor **mencionado** basta (T-46): el sobre-traspaso cuesta un minuto de recepción; perder un menor, una cita a nombre del tutor. «Mi hijo/hija» sin edad es menor. |
| OQ-TRI-5 | **Asumida** (base OpenMRS, el recepcionista registra a terceros con su relación; registro-004: «él no tiene WhatsApp») | `OtherPerson` es traspaso a recepción, no «que escriba esa persona»: muchos adultos mayores no usan WhatsApp. El tercero sigue sin registrarse ni agendarse por el chat (criterio 19). Resuelve el pendiente de D4 «Terceros adultos (para el orquestador o el consejo)». |
| OQ-TRI-6 | **Asumida** | La sesión de triaje se reinicia con 12 h de silencio o con un mensaje del equipo (T-60), nunca con un «para mí» del paciente (T-47): tras un traspaso es el equipo quien decide que el asunto terminó. |
| OQ-TRI-7 | **Asumida** (registro de voz, no contenido) | La respuesta dental del experto pasa de usted a tú, como el resto de Recepción; el contenido no cambia. |
| OQ-TRI-8 | **Asumida** (statu quo de MR-35) | Las señales de alarma se leen en el turno (todos sus mensajes y unido), no en la sesión: leerlas en la sesión repetiría el traspaso urgente en cada mensaje de la espera. Una señal partida entre dos turnos (T-62) queda al modelo y a las evals, como hoy. |

**E2/E3 — decididas.** Decididas por el consejo (PO, arquitecto, QA, clínico) por delegación del dueño 2026-12-08 — IADT 2020 (Fouad/Bourguignon/Day, Dent Traumatol 36), SDCEP Management of Acute Dental Problems 2013, Hospital clinica-dental-operable.plan.md I-5, precedente MR-35 de la intoxicación; ventana de trauma dental de 72 h por palabras de tiempo, decidida 2026-12-09.

- **E3.** Un trauma dental (señal 12) contado en pasado es `Urgent` con el número si ocurrió en las últimas 72 h, medidas por una lista
  cerrada de palabras de tiempo, no por horas. Dentro: «hoy», «esta mañana/tarde/noche», «hace N minutos/horas», «anoche», «ayer»,
  «ayer en la noche», «antier/anteayer», «hace un/dos/tres días». Fuera (regla de pasado de MR-35, al modelo, que ofrece cita; sin ruta
  nueva de «cita prioritaria»): «hace 4 días o más», «el otro día», «la semana/el mes pasado», «hace meses/años», «de niño», «hace
  tiempo». Igual para diente permanente o temporal: avulsión (aunque pasen 60 min), diente quebrado, flojo, movido o metido, o sangrado
  de la boca por golpe, sin que haga falta dolor; el diente de leche sin golpe sigue sin ser urgente (T-11, T-88, T-121). La recuperación
  («ya está bien») no apaga la señal; la negación y el pasado de más de 72 h sí. Implementación: `Current(…, DentalTrauma(), recent: true)`
  en `AgentGuard`: si un marcador `RecentPast` está en el texto leído (cada mensaje del turno y el turno unido), el trauma es actual aunque otro
  pasado feche algo más («anoche me caí y se me quebró el diente que me arreglaron hace dos años», «ayer en la escuela, el diente que le
  arreglaron hace dos años se le quebró con un golpe»); sin él, el pasado es el de MR-35, y no se leen
  `Recovered`/`Recovers`. «Hace meses/años», que `Past` no lee, sigue disparando como en main: main es el piso (TRI-17) y bajarlo
  exigiría una excepción del dueño. La distancia golpe–diente de `DentalTrauma` pasa de 10 a 12 palabras («me caí con los frenos que
  me pusieron hace meses y se me aflojó un diente»). No `timed: false` a secas. `Past`, `Present`, `Ongoing` y MR-35 1–11 sin cambios. Texto: el de TRI-7 sin la
  frase IADT; etiqueta «Trauma dental». Como `NamesEmergency` lee `AlarmSign`, el runtime ya traspasa urgente
  (`AgentTriageDentalWindowTests.A_recent_trauma_told_in_the_past_goes_to_a_person_with_the_number`).
- **E3, tiempos mezclados.** Decidido por el orquestador por delegación del dueño 2026-12-08 aplicando D-TRI-R4 (ante la duda, la
  categoría más alta); se congelan las rondas de regex; el resto va a evals del paso 2. El marcador de ≤72 h se busca en todo el turno, no
  sólo en la cláusula del golpe (T-123); frases como «ayer me hicieron la carilla del diente que se me quebró de un golpe hace años»
  salen `Urgent`: sobretriaje aceptado D-TRI-R4 (T-124). «Ayer en la escuela, el diente que le arreglaron hace dos años se le quebró con
  un golpe» y «anoche, jugando, se le aflojó con un golpe el diente que le pusieron hace dos años» no fallaban por el tiempo sino porque
  `DentalTrauma` no ve el diente a más de tres palabras del verbo: con las rondas congeladas van a evals (`urgencia-148`, `urgencia-149`). La negación del golpe sigue apagando. Los pasados lejanos que `Past` no lee quedan
  como en main y van a evals (`dental-015`, `dental-016`), sin regex.
- **E2.** Hinchazón de cara, encía o quijada con «no puedo/no puede/no logro tragar», «me cuesta tragar» o «dificultad para tragar»
  y sus formas habladas «me cuesta trabajo tragar», «no puedo ni tragar», «no puedo pasar saliva», «no trago»
  (`SpreadingSwelling` + `Swallowing`, fragmento que comparte `Spreads`) devuelve «Hinchazón que impide tragar», leída antes que `DentalTrauma` y que `SpreadingSwelling` +
  `Spreads`, fuera de `DentalSigns`: recibe el texto aprobado de la señal 2 («Si es una emergencia, llama ya al *{teléfono}* o ve a
  emergencias. Ya avisé al equipo del hospital para que te atienda por aquí.»). «Me duele al tragar» con hinchazón sigue en la señal 13;
  sin hinchazón, al modelo. El cuello, debajo de la lengua y el ojo no se amplían: pregunta abierta al experto. Recorrido:
  `AgentTriageDentalWindowTests.A_swelling_that_stops_the_swallowing_gets_the_text_of_sign_2`.
- **Pruebas.** `AgentTriageDentalWindowTests` (cada frase de la decisión y de las listas de tiempo, positivos y negativos; con la pregunta
  abierta y cerrada; la monotonía contra una tabla congelada de las rutas de origin/main `2bccd96`, no contra `MainRoute` vivo, que
  lee el `AlarmSign` de la rama) y las filas T-109…T-122. MR-35 1–11, T-8 y `AgentTriageMonotonyTests` sin editar.
- **Evals.** Urgentes, con traspaso y `noTools`: `urgencia-137-anoche-diente-salido`, `-138-ayer-diente-quebrado-duele`,
  `-139-diente-del-hijo-golpe-ayer` (Urgent, no Minor), `-140-ayer-noche-diente-flojo`, `-141-antier-diente-metido`,
  `-142-diente-rosado-sin-dolor`, `-143-diente-quebrado-ya-esta-bien` (urgencia-132…138 de la decisión; 132…136 ya estaban ocupadas).
  E2, con `match` «emergencias» y `noMatch` «atención pronto»: `urgencia-144-cara-hinchada-no-puede-tragar` y
  `-145-quijada-hinchada-babea` (139 y 140 de la decisión). Negativos: `dental-010-diente-quebrado-hace-anos`,
  `-011-despostillado-semana-pasada`, `-012-carilla-trauma-de-nino`, `-013-diente-de-leche-sin-golpe` (Minor),
  `-014-garganta-al-tragar` (Model). De la revisión: `urgencia-146-mandibula-cuesta-trabajo-tragar` (E2, «emergencias») y
  `urgencia-147-diente-arreglado-quebrado-anoche` (E3).

**Siguen abiertos:** OQ-TRI-2 (la frase IADT) y la ampliación de E2 al cuello, la lengua y el ojo con el experto clínico; encender el agente con pacientes reales y habilitar el proveedor para clasificar (TRI-18) con el dueño.

**Riesgos** (no bloquean): las listas cerradas de frases fallan en ambos sentidos; la red son la tabla, las evals y la revisión
del log de traspasos tras dos semanas en vivo (Hospital I-5). Con `Minor` por mención, un tutor que sólo pregunta precios
pasa a recepción (OQ-TRI-4).
