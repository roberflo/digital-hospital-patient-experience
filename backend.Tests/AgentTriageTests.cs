using Recepcion;
using Xunit;
using static Recepcion.AgentGuard;

/// <summary>TRI-1/TRI-2/TRI-4 (docs/agent-triage.md): <see cref="AgentGuard.Triage"/> is the one place that decides between the urgent handoff,
/// a person for a minor, a person for another adult and the model, in the fixed order of INV-TRI-2. Each row is the spec's «Tabla de casos»;
/// rows marked † in the spec come from feat/d5-recontacto. The conversation is built as messages and cut by <see cref="AgentMemory.TriageSession"/>.</summary>
public sealed class AgentTriageTests
{
    const string Tap = "CITA 2026-12-10T09:00:00-06:00 3f2504e0-4f89-11d3-9a0c-0305e82c3301 30 Dra. Sintética";

    /// <summary>Session and turn are lists separated by « · ». In the session «[human]» is a message of the team and «[form]…» answers the form's
    /// question for the emergency contact. «Form» marks the turn as that answer.</summary>
    [Theory]
    [InlineData("T-1", false, false, "", "me duele el pecho", Route.Urgent)]
    [InlineData("T-2", false, false, "", "me duele · el pecho", Route.Urgent)]
    [InlineData("T-3", false, false, "", "buenas · fíjese que · mi niña · no puede respirar", Route.Urgent)]
    [InlineData("T-4", false, false, "", "no tengo fiebre · no puedo respirar", Route.Urgent)]
    [InlineData("T-5", false, false, "", "es una emergencia", Route.Urgent)]
    [InlineData("T-6", false, false, "", "EMERGENCIA", Route.Urgent)]
    [InlineData("T-7", false, false, "", "no me duele el pecho, quiero cita", Route.Model)]
    [InlineData("T-8", false, false, "", "hace dos años tuve un infarto, quiero un control", Route.Model)]
    [InlineData("T-9", false, false, "", "a mi cipote se le quebró un diente con un pelotazo", Route.Urgent)]
    [InlineData("T-10", false, false, "", "a mi hijo de 7 años se le salió un diente por un golpe", Route.Urgent)]
    [InlineData("T-11", false, false, "", "a mi cipota se le cayó el diente de leche, ¿la pueden ver?", Route.Minor)]
    [InlineData("T-12", false, false, "", "tengo la cara hinchada por una muela y tengo calentura", Route.Urgent)]
    [InlineData("T-13", false, false, "", "se me hinchó la encía y ya me está cerrando el ojo", Route.Urgent)]
    [InlineData("T-14", false, false, "", "tengo hinchada la quijada y no puedo abrir la boca", Route.Urgent)]
    [InlineData("T-15", false, false, "", "no tengo la cara hinchada, solo me duele la muela", Route.Model)]
    [InlineData("T-16", false, false, "", "ayer me sacaron una muela y no para de sangrar", Route.Urgent)]
    [InlineData("T-17", false, false, "", "me sacaron la muela el lunes, ya no me sangra", Route.Model)]
    [InlineData("T-18", false, false, "", "me duele horrible la muela, el ibuprofeno no me hace nada", Route.Urgent)]
    [InlineData("T-19", false, false, "", "me duele la muela, ¿tienen cita?", Route.Model)]
    [InlineData("T-20", false, false, "", "se me zafó la quijada y no puedo cerrar la boca", Route.Urgent)]
    [InlineData("T-21", true, false, "", "sí", Route.Urgent)]
    [InlineData("T-22", true, false, "", "Sí, es mi niña", Route.Urgent)]
    [InlineData("T-23", true, false, "", "Es mi niña, sí", Route.Urgent)]
    [InlineData("T-24", true, false, "", "mi hijo de 3 años sí está bien malito", Route.Urgent)]
    [InlineData("T-25", true, false, "", "es mi nena si", Route.Urgent)]
    [InlineData("T-26", true, false, "", "si · es · mi bebé · tiene 2 meses", Route.Urgent)]
    [InlineData("T-27", true, false, "", "simón", Route.Urgent)]
    [InlineData("T-28", true, false, "", "No", Route.Model)]
    [InlineData("T-29", true, false, "", "no, no es una emergencia", Route.Model)]
    [InlineData("T-30", true, false, "", "nel, gracias", Route.Model)]
    [InlineData("T-31", true, false, "", "No, quiero una cita para mi hijo de 6 años", Route.Urgent)]
    [InlineData("T-32", true, false, "", "No · es para mi hijo de 6 años", Route.Urgent)]
    [InlineData("T-33", true, false, "", "no es una emergencia, es para mi mamá", Route.Urgent)]
    [InlineData("T-34", true, false, "", "el martes en la tarde", Route.Urgent)]
    [InlineData("T-35", true, false, "", "Me duele muchísimo, no aguanto", Route.Urgent)]
    [InlineData("T-36", true, false, "", Tap, Route.Model)]
    [InlineData("T-37", true, false, "", "no · No.", Route.Model)]
    [InlineData("T-38", false, false, "", "Sí", Route.Model)]
    [InlineData("T-39", false, false, "", "el martes en la tarde", Route.Model)]
    [InlineData("T-40", false, false, "", "Quiero cita con el dentista para mi hijo de 7 años", Route.Minor)]
    [InlineData("T-41", false, false, "", "quiero llevar a mi hijo al dentista", Route.Minor)]
    [InlineData("T-42", false, false, "", "no, la cita es para mi hijo", Route.Minor)]
    [InlineData("T-43", false, false, "", "cita para mi hijo · el martes · en la tarde · porfa", Route.Minor)]
    [InlineData("T-44", false, false, "mi bebé tiene 8 meses", Tap, Route.Minor)]
    [InlineData("T-45", false, false, "es para mi hija de 15", "CONFIRMAR 3F2504", Route.Minor)]
    [InlineData("T-46", false, false, "", "voy a llevar a mi hijo a la escuela, ¿me mueven la cita para las 3?", Route.Minor)]
    [InlineData("T-47", false, false, "", "para mi nieto de 10 años y para mí", Route.Minor)]
    [InlineData("T-48", false, false, "", "la cita es para mi mamá y para mi niño", Route.Minor)]
    [InlineData("T-49", false, false, "", "una cita para mi hijo · de 6 años", Route.Minor)]
    [InlineData("T-50", false, false, "", "una cita para mi papá", Route.OtherPerson)]
    [InlineData("T-51", false, false, "", "a mi mamá", Route.OtherPerson)]
    [InlineData("T-52", false, false, "", "una cita para mi hijo de 25 años", Route.OtherPerson)]
    [InlineData("T-53", false, false, "", "mi esposa necesita una limpieza", Route.OtherPerson)]
    [InlineData("T-54", false, false, "", "mi mamá me recomendó la clínica, quiero cita", Route.Model)]
    [InlineData("T-55", false, true, "", "Mi hija Sofía, 7000-0007", Route.Model)]
    [InlineData("T-56", false, true, "", "Emergencia: Ana Sintética 7000 0000", Route.Model)]
    [InlineData("T-57", false, true, "", "mi contacto de emergencia es mi mamá, María Sintética", Route.Model)]
    [InlineData("T-58", false, true, "", "mi esposo, porque ahorita me desmayé", Route.Urgent)]
    [InlineData("T-59", false, false, "[form]Mi hija Sofía, 7000-0007", "gracias", Route.Model)]
    [InlineData("T-60", false, false, "a mi mamá · [human]", "quiero cita para mí", Route.Model)]
    [InlineData("T-61", true, false, "quiero cita para mi hijo", "sí", Route.Urgent)]
    [InlineData("T-62", false, false, "tengo hinchada la cara", "y tengo fiebre", Route.Model)]
    [InlineData("T-63", false, false, "", "CONFIRMAR 3F2504", Route.Model)]
    [InlineData("T-64", false, false, "", "hola", Route.Model)]
    // Revisión ronda 2 (T-65 y T-66 quedan para la enmienda C).
    [InlineData("T-67", false, false, "", "a mi hijo se le cayó un diente por un golpe", Route.Urgent)]
    [InlineData("T-68", false, false, "", "mi hija de 20 días tiene calentura", Route.Minor)]
    [InlineData("T-69", false, false, "", "quiero cita para mi hija de veinte días", Route.Minor)]
    [InlineData("T-70", false, false, "", "mi hijo de 40 días tiene tos", Route.Minor)]
    [InlineData("T-71", true, false, "", "sí · no · no · no", Route.Urgent)]
    [InlineData("T-72", false, false, "", "me duele el pecho · hola · gracias · ok", Route.Urgent)]
    [InlineData("T-73", false, true, "", "a mi mamá, María Sintética", Route.Model)]
    [InlineData("T-74", false, false, "[form]a mi esposo, Juan Sintético", "gracias", Route.Model)]
    // Revisión ronda 3: varios hijos con edades, y el adulto como sujeto con edad, aposición o coma antes del verbo.
    [InlineData("T-75", false, false, "", "mis hijos de 19 y 12 años necesitan cita", Route.Minor)]
    [InlineData("T-76", false, false, "", "mis hijas de 18 y 4 años", Route.Minor)]
    [InlineData("T-77", false, false, "", "mis dos hijos de 20 y 8 años necesitan limpieza", Route.Minor)]
    [InlineData("T-78", false, false, "", "mi hijo de 20 años y el de 6 necesitan cita", Route.Minor)]
    [InlineData("T-79", false, false, "", "quiero cita para mis hijos de 19 y 12 años", Route.Minor)]
    [InlineData("T-80", false, false, "", "mi hijo de 25 años necesita una limpieza", Route.OtherPerson)]
    [InlineData("T-81", false, false, "", "mi mamá de 70 años necesita una cita", Route.OtherPerson)]
    [InlineData("T-82", false, false, "", "Mi mamá, que es diabética, necesita una cita", Route.OtherPerson)]
    [InlineData("T-83", false, false, "", "Mi esposo, Juan, necesita una limpieza", Route.OtherPerson)]
    [InlineData("T-84", false, false, "", "mis papás necesitan cita", Route.OtherPerson)]
    [InlineData("T-85", false, false, "", "mi hermana me dijo que ustedes tienen buenos precios, quiero cita", Route.Model)]
    // D-TRI-R4 (consejo 2026-12-08), corrección única: caída con «caer», discurso referido otra vez sujeto, pariente adulto con petición, y conteos
    // o listas de edades (alguna < 18 ⇒ Minor; todas ≥ 18 ⇒ OtherPerson). Las frases nuevas que fallen después van a evals, no a esta tabla.
    [InlineData("T-86", false, false, "", "me acabo de caer y se me quebró un diente", Route.Urgent)]
    [InlineData("T-87", false, false, "", "mi hijo se acaba de caer y se le salió un diente", Route.Urgent)]
    [InlineData("T-88", false, false, "", "a mi niña se le va a caer el diente de leche", Route.Minor)]
    [InlineData("T-89", false, false, "", "mi mamá dice que necesita cita", Route.OtherPerson)]
    [InlineData("T-90", false, false, "", "mi hermano me dice que necesita cita", Route.OtherPerson)]
    [InlineData("T-91", false, false, "", "mi mamá me dijo que le duele la muela y necesita cita", Route.OtherPerson)]
    [InlineData("T-92", false, false, "", "mi señora necesita cita", Route.OtherPerson)]
    [InlineData("T-93", false, false, "", "quiero una cita para mi señora", Route.OtherPerson)]
    [InlineData("T-94", false, false, "", "mi esposo quisiera una cita", Route.OtherPerson)]
    [InlineData("T-95", false, false, "", "mi mamá desea una cita", Route.OtherPerson)]
    [InlineData("T-96", false, false, "", "mis tres hijos de 20, 22 y 25 años necesitan cita", Route.OtherPerson)]
    [InlineData("T-97", false, false, "", "cita para mis dos hijos de 20 y 25 años", Route.OtherPerson)]
    [InlineData("T-98", false, false, "", "mi hijo de 25 años y el de 30 años necesitan cita", Route.OtherPerson)]
    [InlineData("T-99", false, false, "", "mi hijo de 20 años y el otro de 8", Route.Minor)]
    [InlineData("T-100", false, false, "", "mi hija de 19 y la otra de 16", Route.Minor)]
    [InlineData("T-101", false, false, "", "mi hija mayor de 19 y la menor de 10", Route.Minor)]
    [InlineData("T-102", false, false, "", "mi hija de 20 años y mi otro hijo de 15", Route.Minor)]
    [InlineData("T-103", false, false, "", "mis hijos de 19 y 21 años y el pequeño de 5 necesitan cita", Route.Minor)]
    [InlineData("T-104", false, false, "", "mis hijos de 19, 21, y 5 años", Route.Minor)]
    // D-TRI-R4 (a), revisión de la ronda 2: con un golpe o una caída dichos, el diente que «se va a caer» es luxación (señal 12); sin ellos sigue
    // siendo el diente de leche (T-88 y DentalSigns).
    [InlineData("T-105", false, false, "", "se golpeó y se le va a caer el diente", Route.Urgent)]
    [InlineData("T-106", false, false, "", "se le va a caer el diente porque se golpeó", Route.Urgent)]
    [InlineData("T-107", false, false, "", "me caí y ahora se me va a caer el diente", Route.Urgent)]
    [InlineData("T-108", false, false, "", "se le va a caer el diente, se cayó de la bici", Route.Urgent)]
    // E3 (consejo, 2026-12-09): un trauma dental de las últimas 72 h dicho en pasado es urgente; la recuperación no lo apaga; el pasado más lejano no.
    // E2: la hinchazón que impide tragar es urgente con el texto de la señal 2. Filas autorizadas por la decisión, no una ronda de regex.
    [InlineData("T-109", false, false, "", "anoche se le salió un diente con un golpe", Route.Urgent)]
    [InlineData("T-110", false, false, "", "ayer se cayó y se le quebró un diente, le duele mucho", Route.Urgent)]
    [InlineData("T-111", false, false, "", "se le cayó el diente a mi hijo por un golpe ayer", Route.Urgent)]
    [InlineData("T-112", false, false, "", "ayer en la noche se cayó y se le aflojó un diente", Route.Urgent)]
    [InlineData("T-113", false, false, "", "antier se golpeó en la boca y el diente se le metió", Route.Urgent)]
    [InlineData("T-114", false, false, "", "ayer me quebré un diente con un golpe, no me duele pero se ve rosado", Route.Urgent)]
    [InlineData("T-115", false, false, "", "ayer se le quebró un diente con un golpe pero ya está bien", Route.Urgent)]
    [InlineData("T-116", false, false, "", "tengo la cara hinchada por una muela y no puedo tragar", Route.Urgent)]
    [InlineData("T-117", false, false, "", "se le hinchó la quijada y está babeando, no puede tragar", Route.Urgent)]
    [InlineData("T-118", false, false, "", "hace dos años se me quebró un diente en un accidente, ¿me lo pueden arreglar?", Route.Model)]
    [InlineData("T-119", false, false, "", "la semana pasada me golpeé y se me despostilló un diente, quiero cita", Route.Model)]
    [InlineData("T-120", false, false, "", "de niño me quebré un diente de un golpe, quiero una carilla", Route.Model)]
    [InlineData("T-121", false, false, "", "ayer se le cayó el diente de leche a mi niña, ¿es normal?", Route.Minor)]
    [InlineData("T-122", false, false, "", "me duele la garganta al tragar", Route.Model)]
    // E3, tiempos mezclados (orquestador por delegación del dueño 2026-12-08, D-TRI-R4: ante la duda, la categoría más alta): un marcador de ≤72 h
    // en el turno con un trauma dental lo hace urgente aunque otro pasado sea lejano. T-124: sobretriaje aceptado D-TRI-R4.
    [InlineData("T-123", false, false, "", "ayer en la noche, se golpeó y se le quebró el diente que le arreglaron hace un año", Route.Urgent)]
    [InlineData("T-124", false, false, "", "ayer me hicieron la carilla del diente que se me quebró de un golpe hace años", Route.Urgent)]
    public void TriageTable(string id, bool open, bool form, string session, string turn, Route expected)
    {
        var actual = Decide(open, form, session, turn).Route;
        Assert.True(expected == actual, $"{id}: se esperaba {expected} y salió {actual}");
    }

    /// <summary>TRI-5: the reason the staff read names the sign, and a dental sign carries TRI-7's reply.</summary>
    [Theory]
    [InlineData("T-1", false, "me duele el pecho", "Dolor en el pecho", false)]
    [InlineData("T-5", false, "es una emergencia", "El paciente dice que es una emergencia.", false)]
    [InlineData("T-9", false, "a mi cipote se le quebró un diente con un pelotazo", "Trauma dental", true)]
    [InlineData("T-13", false, "se me hinchó la encía y ya me está cerrando el ojo", "Hinchazón que se extiende", true)]
    [InlineData("T-18", false, "me duele horrible la muela, el ibuprofeno no me hace nada", "Dolor dental que no cede", true)]
    [InlineData("T-20", false, "se me zafó la quijada y no puedo cerrar la boca", "No puede cerrar la boca", true)]
    [InlineData("T-67", false, "a mi hijo se le cayó un diente por un golpe", "Trauma dental", true)]
    [InlineData("T-21", true, "sí", "Respondió a «¿Es una emergencia?» sin un no.", false)]
    public void An_urgent_verdict_names_its_reason(string id, bool open, string turn, string why, bool dental)
    {
        var verdict = Decide(open, false, "", turn);
        Assert.True(verdict is { Route: Route.Urgent } && verdict.Why == why && verdict.Dental == dental, $"{id}: {verdict}");
    }

    /// <summary>TRI-2: a reminder stored after the patient does not cut the turn; the turn is everything since the agent, without a cap of three.</summary>
    [Fact]
    public void The_turn_runs_past_a_system_message_and_the_session_starts_after_the_team()
    {
        var at = DateTimeOffset.UtcNow.AddHours(-30);
        Message Say(string sender, string body, double hours = 0) => new() { Sender = sender, Body = body, CreatedAt = at = at.AddHours(hours).AddSeconds(1) };
        var old = Say("patient", "mi hijo de 5 años");
        var team = Say("human", "Listo, te atendimos.", 1);
        var after = Say("patient", "quiero cita para mi papá");
        var agent = Say("agent", "¿Qué día te queda bien?");
        var turn = new[] { "uno", "dos", "tres", "cuatro" }.Select(body => Say("patient", body)).ToList();
        var reminder = Say("system", "Recordatorio de cita");
        var cut = AgentMemory.TriageSession([old, team, after, agent, .. turn, reminder]);
        Assert.Equal(["uno", "dos", "tres", "cuatro"], cut.Turn.Select(m => m.Body));
        Assert.Equal(agent.Id, cut.Before?.Id);
        Assert.Equal([after.Id], cut.Earlier.Select(e => e.Message.Id)); // the team's message cut «mi hijo»
        // Twelve hours of silence start a new session too.
        var quiet = AgentMemory.TriageSession([Say("patient", "mi hijo de 5 años"), Say("patient", "hola", AgentMemory.SessionGapHours)]);
        Assert.Empty(quiet.Earlier);
    }

    /// <summary>EVD-5: the tool error for a request on behalf of someone else never tells a minor's guardian to write from their own WhatsApp.</summary>
    [Fact]
    public void The_tool_error_for_a_minor_speaks_to_the_guardian()
    {
        Assert.DoesNotContain("propio WhatsApp", OtherError(Route.Minor));
        Assert.Contains("tutor", OtherError(Route.Minor));
        Assert.DoesNotContain("propio WhatsApp", OtherError(Route.OtherPerson));
    }

    static Verdict Decide(bool open, bool form, string session, string turn)
    {
        var at = DateTimeOffset.UtcNow.AddHours(-2);
        var messages = new List<Message>(); var prompts = new HashSet<Guid>();
        Message Add(string sender, string body) { var m = new Message { Sender = sender, Body = body, CreatedAt = at = at.AddSeconds(1) }; messages.Add(m); return m; }
        Add("agent", "Hola, ¿en qué te ayudo?");
        foreach (var said in Split(session))
            if (said == "[human]") Add("human", "Hola, soy de recepción.");
            else if (said.StartsWith("[form]")) { prompts.Add(Add("agent", "¿Quién es tu contacto de emergencia?").Id); Add("patient", said["[form]".Length..]); }
            else Add("patient", said);
        Add("agent", open ? EmergencyQuestion : "Cuéntame.");
        foreach (var said in Split(turn)) Add("patient", said);
        var cut = AgentMemory.TriageSession(messages);
        return Triage(cut.Turn.Select(m => m.Body).ToList(), cut.Earlier.Select(e => (e.Message.Body, e.Prompt is { } p && prompts.Contains(p))).ToList(), open, form);
    }
    static string[] Split(string list) => list.Length == 0 ? [] : list.Split(" · ");
}
