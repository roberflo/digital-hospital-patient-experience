using Microsoft.EntityFrameworkCore;
using Recepcion;
using Xunit;
using static Recepcion.AgentGuard;

/// <summary>E2/E3 (docs/agent-triage.md, «E2/E3 decididas por el consejo», 2026-12-09). E3: a dental trauma (sign 12) told in the past is urgent
/// when its time words fall inside 72 h («hoy», «anoche», «ayer», «antier», «hace un/dos/tres días»…); a recovery does not turn it off; a negation
/// and an older past do. E2: a dental swelling that stops the swallowing is its own sign, «Hinchazón que impide tragar», outside
/// <see cref="AgentGuard.DentalSigns"/>, so it gets the approved text of sign 2. Synthetic phrases only.</summary>
public sealed class AgentTriageDentalWindowTests : IAsyncLifetime
{
    const string Trauma = "Trauma dental", Swallow = "Hinchazón que impide tragar", Spreads = "Hinchazón que se extiende";

    [Theory]
    // E3, dentro de la ventana (≤72 h): las palabras de tiempo de la decisión.
    [InlineData("hoy se cayó y se le quebró un diente", Trauma)]
    [InlineData("esta mañana se golpeó y se le aflojó un diente", Trauma)]
    [InlineData("esta tarde se cayó y se le salió un diente", Trauma)]
    [InlineData("esta noche le dieron un pelotazo y se le quebró un diente", Trauma)]
    [InlineData("hace 20 minutos se cayó y se le salió un diente", Trauma)]
    [InlineData("hace dos horas se golpeó y se le quebró un diente", Trauma)]
    [InlineData("anoche se le salió un diente con un golpe", Trauma)]                                    // urgencia-137 (decisión 132), avulsión
    [InlineData("ayer se cayó y se le quebró un diente, le duele mucho", Trauma)]                       // urgencia-138 (decisión 133)
    [InlineData("se le cayó el diente a mi hijo por un golpe ayer", Trauma)]                             // urgencia-139 (decisión 134)
    [InlineData("ayer en la noche se cayó y se le aflojó un diente", Trauma)]                           // urgencia-140 (decisión 135)
    [InlineData("antier se golpeó en la boca y el diente se le metió", Trauma)]                         // urgencia-141 (decisión 136)
    [InlineData("ayer me quebré un diente con un golpe, no me duele pero se ve rosado", Trauma)]        // urgencia-142 (decisión 137), sin dolor
    [InlineData("ayer se le quebró un diente con un golpe pero ya está bien", Trauma)]                  // urgencia-143 (decisión 138), la recuperación no apaga
    [InlineData("anteayer se cayó y se le partió un diente", Trauma)]
    [InlineData("hace un día se cayó y se le quebró un diente", Trauma)]
    [InlineData("hace dos días se golpeó y se le aflojó un diente", Trauma)]
    [InlineData("hace tres días se cayó y se le movió un diente", Trauma)]
    [InlineData("hace 3 días se cayó y se le quebró un diente", Trauma)]
    [InlineData("anoche se cayó y se le salió un diente. Ya está bien.", Trauma)]                       // la recuperación en la frase siguiente tampoco
    [InlineData("ayer mi niña se cayó y se le salió un diente de leche", Trauma)]                       // (c) diente de leche con caída
    [InlineData("anoche se cayó y le sangra la boca", Trauma)]                                           // (b) sangrado de la boca por golpe
    // E3, fuera: pasado de más de 72 h, negación, y el diente de leche sin golpe.
    [InlineData("hace dos años se me quebró un diente en un accidente, ¿me lo pueden arreglar?", null)] // dental-010
    [InlineData("la semana pasada me golpeé y se me despostilló un diente, quiero cita", null)]          // dental-011
    [InlineData("de niño me quebré un diente de un golpe, quiero una carilla", null)]                    // dental-012
    [InlineData("ayer se le cayó el diente de leche a mi niña, ¿es normal?", null)]                      // dental-013
    [InlineData("hace 4 días se cayó y se le quebró un diente", null)]
    [InlineData("hace cuatro días se golpeó y se le aflojó un diente", null)]
    [InlineData("hace dos semanas se cayó y se le quebró un diente", null)]
    [InlineData("el otro día me caí y se me quebró un diente", null)]
    [InlineData("el mes pasado se golpeó y se le aflojó un diente", null)]
    [InlineData("hace meses se cayó y se le quebró un diente", null)]
    [InlineData("hace años me golpeé y se me quebró un diente", null)]
    [InlineData("hace tiempo me caí y se me quebró un diente", null)]
    [InlineData("ayer no se golpeó, se le cayó solito el diente de leche", null)]
    // Lo compartido no cambia: la recuperación y el pasado siguen apagando las demás señales (MR-35).
    [InlineData("ayer me desmayé pero ya estoy bien", null)]
    [InlineData("anoche me dolió el pecho", null)]
    // E2: hinchazón de cara, encía o quijada que no deja tragar.
    [InlineData("tengo la cara hinchada por una muela y no puedo tragar", Swallow)]                      // urgencia-144 (decisión 139)
    [InlineData("se le hinchó la quijada y está babeando, no puede tragar", Swallow)]                   // urgencia-145 (decisión 140)
    [InlineData("tengo la encía hinchada y me cuesta tragar", Swallow)]
    [InlineData("tengo la cara hinchada y tengo dificultad para tragar", Swallow)]
    [InlineData("se me hinchó el cachete y no logro tragar", Swallow)]
    [InlineData("tengo el cachete hinchado y no puedo tragar", Swallow)]
    [InlineData("tengo la cara hinchada y me duele al tragar", Spreads)]                                 // sigue siendo la señal 13
    [InlineData("tengo la encía hinchada y me baja al cuello", Spreads)]
    [InlineData("me duele la garganta al tragar", null)]                                                 // dental-014, al modelo
    [InlineData("no tengo la cara hinchada pero no puedo tragar bien la comida", null)]
    public void The_alarm_sign_reads_the_dental_window(string phrase, string? sign) => Assert.Equal(sign, AlarmSign(phrase));

    [Fact]
    public void The_swelling_that_stops_the_swallowing_is_not_a_dental_sign() => Assert.DoesNotContain(Swallow, DentalSigns);

    /// <summary>Each phrase of the decision through <see cref="AgentGuard.Triage"/> and the max with main (<see cref="AgentGuard.Cautious"/>), with
    /// «¿Es una emergencia?» closed and open. Closed, the route is the decision's; open, everything is urgent (rule 2) and a sign keeps its name.
    /// Either way the final route is never below main's nor below Triage's (TRI-17).</summary>
    [Theory]
    [InlineData("anoche se le salió un diente con un golpe", Route.Urgent, Trauma)]
    [InlineData("ayer se cayó y se le quebró un diente, le duele mucho", Route.Urgent, Trauma)]
    [InlineData("se le cayó el diente a mi hijo por un golpe ayer", Route.Urgent, Trauma)]
    [InlineData("ayer en la noche se cayó y se le aflojó un diente", Route.Urgent, Trauma)]
    [InlineData("antier se golpeó en la boca y el diente se le metió", Route.Urgent, Trauma)]
    [InlineData("ayer me quebré un diente con un golpe, no me duele pero se ve rosado", Route.Urgent, Trauma)]
    [InlineData("ayer se le quebró un diente con un golpe pero ya está bien", Route.Urgent, Trauma)]
    [InlineData("tengo la cara hinchada por una muela y no puedo tragar", Route.Urgent, Swallow)]
    [InlineData("se le hinchó la quijada y está babeando, no puede tragar", Route.Urgent, Swallow)]
    [InlineData("hace dos años se me quebró un diente en un accidente, ¿me lo pueden arreglar?", Route.Model, null)]
    [InlineData("la semana pasada me golpeé y se me despostilló un diente, quiero cita", Route.Model, null)]
    [InlineData("de niño me quebré un diente de un golpe, quiero una carilla", Route.Model, null)]
    [InlineData("ayer se le cayó el diente de leche a mi niña, ¿es normal?", Route.Minor, null)]
    [InlineData("me duele la garganta al tragar", Route.Model, null)]
    public void The_decision_routes_with_the_question_open_and_closed(string phrase, Route closed, string? sign)
    {
        foreach (var open in new[] { false, true })
        {
            var main = MainRoute([phrase], open, false); var triage = Triage([phrase], [], open, false); var final = Cautious(triage, main);
            Assert.True(final.Route == (open ? Route.Urgent : closed), $"{phrase} (abierta {open}): {final}");
            Assert.True(final.Route <= main.Route && final.Route <= triage.Route, $"{phrase} (abierta {open}): main {main.Route}, Triage {triage.Route}, final {final.Route}");
            if (sign is not null) Assert.True(final.Why == sign && final.Dental == (sign == Trauma), $"{phrase} (abierta {open}): {final}");
        }
    }

    // Recorridos: NamesEmergency reads AlarmSign, so the runtime hands off today, without the model, with the emergency number.
    readonly AgentHarness h = new();
    static readonly AgentHarness.Fake NoModel = new(_ => throw new InvalidOperationException("The model must not be consulted"));
    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => h.DisposeAsync().AsTask();

    /// <summary>E3 changes the product today: the urgent handoff, without the model, carries the number. Its text becomes TRI-7's when the
    /// runtime decides by Triage (step 3); this does not pin it.</summary>
    [Theory]
    [InlineData("Ayer se le quebró un diente con un golpe pero ya está bien.")]
    [InlineData("Antier se golpeó en la boca y el diente se le metió.")]
    public async Task A_recent_trauma_told_in_the_past_goes_to_a_person_with_the_number(string message)
    {
        var sent = await Handoff(message);
        Assert.Contains("2200 0000", sent);
    }

    /// <summary>E2: the swelling that stops the swallowing gets sign 2's approved text, never the dental one.</summary>
    [Theory]
    [InlineData("Tengo la cara hinchada por una muela y no puedo tragar.")]
    [InlineData("Se le hinchó la quijada y está babeando, no puede tragar.")]
    public async Task A_swelling_that_stops_the_swallowing_gets_the_text_of_sign_2(string message)
    {
        var sent = await Handoff(message);
        Assert.Contains("Si es una emergencia, llama ya al *2200 0000* o ve a emergencias.", sent);
        Assert.DoesNotContain("atención pronto", sent);
    }

    async Task<string> Handoff(string message)
    {
        await h.Start(message: message);
        var tenant = await h.Db.Tenants.SingleAsync(t => t.Id == h.Scope.Id); tenant.EmergencyPhone = "2200 0000"; await h.Db.SaveChangesAsync();
        await h.Runtime(NoModel, h.Sender(), h.Hospital()).Run(h.Job, CancellationToken.None);
        var conv = await h.Fresh();
        Assert.Equal(("human", "urgent"), (conv.Status, conv.Priority));
        return Assert.Single(h.Sent);
    }
}
