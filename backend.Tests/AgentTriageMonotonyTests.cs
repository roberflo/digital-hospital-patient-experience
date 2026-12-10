using System.Reflection;
using Recepcion;
using Xunit;
using static Recepcion.AgentGuard;

/// <summary>TRI-17 (D-TRI-R4, docs/agent-triage.md): the final route is the most cautious of main's reading (<see cref="AgentGuard.MainRoute"/>) and
/// <see cref="AgentGuard.Triage"/>, Urgent &gt; Minor &gt; OtherPerson &gt; Model. Over every row of <c>TriageTable</c> and the phrases the reviews of
/// rounds 1–3 measured, each with «¿Es una emergencia?» open and closed, the final route is never below main's nor below Triage's.
/// New phrases that fail go to evals/agent/cases (TRI-S4), not here and not to a new regex.</summary>
public sealed class AgentTriageMonotonyTests
{
    /// <summary>The phrases of the reviews of rounds 1, 2 and 3 (2026-12-09), as the patient wrote them.</summary>
    static readonly string[] Rounds =
    [
        // Ronda 1
        "con el golpe se le cayó el diente", "le pegaron un pelotazo y se le cayó un diente", "se me cayó un diente por una caída",
        "se cayó y se le cayeron dos dientes", "se golpeó y perdió un diente", "me caí y se me aflojó un diente", "se le quebró el diente al caerse",
        "a mi hijo se le cayó un diente por un golpe", "mi hija de 20 días tiene calentura", "quiero cita para mi hija de veinte días",
        "me sacaron la muela y no para el sangrado", "me sacaron una muela y no me para la sangre", "me duele la muela y nada me la quita",
        "me tomé 3 acetaminofén y sigue el dolor de muela", "me pegaron y se me quebró un diente", "mi chiquito necesita cita", "mija tiene dolor",
        "cita para el niño", "cita para mi señora", "CONFIRMAR sí",
        // Ronda 2
        "mis hijos de 19 y 12 años necesitan cita", "mis hijas de 18 y 4 años", "mis dos hijos de 20 y 8 años necesitan limpieza",
        "mi hijo de 20 años y el de 6 necesitan cita", "quiero cita para mis hijos de 19 y 12 años", "anoche se le salió un diente con un golpe",
        "ayer se cayó y se le salió un diente", "anoche le dieron un pelotazo y se le quebró un diente", "ayer se cayó y se le quebró un diente, le duele mucho",
        "ayer en la noche se cayó y se le aflojó un diente", "se pegó en la boca y se le quebró un diente", "le pegaron en la boca y se le cayó un diente",
        "se le zafó un diente con el golpe", "se resbaló y se le quebró un diente", "se tropezó y se le partió un diente", "en una pelea le botaron un diente",
        "mi hijo de 25 años necesita una limpieza", "mi mamá de 70 años necesita una cita", "Mi mamá, que es diabética, necesita una cita",
        "Mi esposo, Juan, necesita una limpieza", "se le va a caer el diente, ya está flojo", "mi hijo de 30 kilos necesita cita", "¿no es una emergencia?",
        // Ronda 3
        "me acabo de caer y se me quebró un diente", "mi hijo se acaba de caer y se le salió un diente", "al caer se le quebró el diente",
        "al caer de la cama se le salió un diente", "se fue a caer y se le partió el diente", "se dejó caer y se le quebró un diente",
        "iba cayendo y se me partió un diente", "me vine a caer y tengo el diente flojo", "mi hijo de 20 años y el otro de 8", "mi hija de 19 y la otra de 16",
        "mi hija mayor de 19 y la menor de 10", "mi hija de 20 años y mi otro hijo de 15", "mis hijos de 19 y 21 años y el pequeño de 5 necesitan cita",
        "mi hijo de 25 y la niña de 3", "mi nieta de 22 y su bebé", "mi sobrino de 30 y su hijo de 2",
        "tengo dos hijos, uno de 19 y otro de 12, quiero cita para los dos", "mis dos hijos de 20 y 25 años necesitan cita",
        "cita para mis dos hijos de 20 y 25 años", "mis tres hijos de 20, 22 y 25 años necesitan cita", "mi hijo de 25 años y el de 30 años necesitan cita",
        "mi mamá dice que necesita cita", "mi hermano me dice que necesita cita", "mi mamá me dijo que le duele la muela y necesita cita",
        "me di contra la mesa y se me quebró un diente", "me cayó una piedra en la boca y se me quebró un diente", "se me quebró un diente jugando futbol",
        "mi señora necesita cita", "mi esposo quisiera una cita", "mi mamá desea una cita", "Le escribo por mi papá", "es para mi viejita", "mi nenita",
        "mi chiquita", "mi cipotillo", "para la niña", "mi hija tiene 38 de fiebre", "mis hijos de 19, 21, y 5 años", "urgente", "es una urgencia",
        "necesito atención urgente",
    ];

    public static IEnumerable<object[]> Corpus()
    {
        // Every row of the table as it is written, read back from its attributes: a row added there is checked here too.
        var table = typeof(AgentTriageTests).GetMethod(nameof(AgentTriageTests.TriageTable))!.GetCustomAttributes<InlineDataAttribute>();
        foreach (var row in table.SelectMany(a => a.GetData(null!))) yield return [row[0], row[1], row[2], row[3], row[4]];
        foreach (var (phrase, i) in Rounds.Select((p, i) => (p, i)))
            foreach (var open in new[] { false, true }) yield return [$"R-{i + 1}{(open ? " abierta" : "")}", open, false, "", phrase];
    }

    [Theory]
    [MemberData(nameof(Corpus))]
    public void The_final_route_is_never_below_main_nor_below_triage(string id, bool open, bool form, string session, string turn)
    {
        var (main, triage) = Read(open, form, session, turn);
        var final = Cautious(triage, main);
        Assert.True(final.Route <= main.Route && final.Route <= triage.Route, $"{id}: main {main.Route}, Triage {triage.Route}, final {final.Route}");
        Assert.True(final == (triage.Route <= main.Route ? triage : main), $"{id}: on a tie the final verdict is Triage's, with its reason: {final}");
    }

    /// <summary>Main's reading as main has it today: «sí» first to the open question, the third party only in the latest message, the alarm in the
    /// last three. Where Triage reads less, the final route still holds main's.</summary>
    [Theory]
    [InlineData(true, "sí, por favor", Route.Urgent)]
    [InlineData(false, "registra a mi papá", Route.OtherPerson)]
    [InlineData(false, "me duele el pecho", Route.Urgent)]
    [InlineData(false, "hola", Route.Model)]
    public void Main_route_is_main_reading(bool open, string turn, Route expected) => Assert.Equal(expected, MainRoute([turn], open, false).Route);

    /// <summary>The property above holds by construction of <see cref="AgentGuard.Cautious"/>, whatever Triage says. This one measures Triage itself:
    /// the rows where Triage alone reads less than main are exactly these, the ones where the max is what keeps main's route. A change to Triage
    /// that drops another row below main fails here, and so does one that lifts a pinned row (then it leaves this list).</summary>
    [Fact]
    public void Triage_alone_is_below_main_only_on_the_pinned_rows()
    {
        var below = Corpus().Where(row => Read((bool)row[1], (bool)row[2], (string)row[3], (string)row[4]) is var (main, triage) && triage.Route > main.Route)
            .Select(row => (string)row[0]).ToArray();
        Assert.Equal(BelowMain, below);
    }
    // R-20 abierta: «CONFIRMAR sí» with «¿Es una emergencia?» open. Main's Affirms reads «confirmar» as a yes (Urgent); Triage reads the tap as
    // no answer at all (OQ-TRI-3, Model). The final route is main's Urgent.
    static readonly string[] BelowMain = ["R-20 abierta"];

    static (Verdict Main, Verdict Triage) Read(bool open, bool form, string session, string turn)
    {
        var said = Split(turn);
        var earlier = Split(session); earlier = earlier[(Array.LastIndexOf(earlier, "[human]") + 1)..]; // the team's message starts the session again
        return (MainRoute(said, open, form), Triage(said, earlier.Select(m => m.StartsWith("[form]") ? (m["[form]".Length..], true) : (m, false)).ToList(), open, form));
    }

    static string[] Split(string list) => list.Length == 0 ? [] : list.Split(" · ");
}
