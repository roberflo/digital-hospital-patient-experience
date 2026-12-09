using Microsoft.EntityFrameworkCore;
using Recepcion;
using Xunit;

/// <summary>docs/reception-agent.md, criterios 62–64: after the agent hands a conversation to the team and until a person
/// answers, the patient is not left in silence. No model is consulted while waiting. Synthetic people only.</summary>
public sealed class AgentWaitingTests : IAsyncLifetime
{
    readonly AgentHarness h = new();
    static readonly AgentHarness.Fake NoModel = new(_ => throw new InvalidOperationException("The model must not be consulted"));
    public async Task InitializeAsync()
    {
        await h.Start(message: "PERSONA"); await h.Link();
        var tenant = await h.Db.Tenants.SingleAsync(t => t.Id == h.Scope.Id); tenant.EmergencyPhone = "2200 0000"; await h.Db.SaveChangesAsync();
        await Run(); h.Sent.Clear(); h.Interactive.Clear(); // the agent handed the conversation to the team
    }
    public Task DisposeAsync() => h.DisposeAsync().AsTask();
    Task Run() => h.Runtime(NoModel, h.Sender(), h.Hospital()).Run(h.Job, CancellationToken.None);
    async Task Say(string text) { await h.Say("patient", text); await Run(); }
    /// <summary>Moves everything so far into the past, as if the patient had been waiting that long.</summary>
    async Task Wait(TimeSpan time)
    {
        foreach (var message in await h.Db.Messages.Where(x => x.ConversationId == h.Conversation.Id).ToListAsync()) message.CreatedAt -= time;
        foreach (var step in await h.Db.Activities.Where(x => x.ConversationId == h.Conversation.Id).ToListAsync()) step.CreatedAt -= time;
        await h.Db.SaveChangesAsync();
    }

    /// <summary>Review of salida C: a reminder stored after the patient's emergency (its time is the server's, the patient's WhatsApp's) still lets the
    /// waiting patient get the urgent handoff, never the silence of a recent derivation.</summary>
    [Fact]
    public async Task AnEmergencyWithAReminderStoredAfterItIsTheUrgentHandoffWhileWaiting()
    {
        var said = await h.Say("patient", "no puedo respirar"); var job = h.Job;
        await h.Say("system", "Recordatorio: tienes cita mañana a las 9:00.", said.CreatedAt.AddSeconds(2));

        await h.Runtime(NoModel, h.Sender(), h.Hospital()).Run(job, CancellationToken.None);

        Assert.Equal("urgent", (await h.Fresh()).Priority);
        Assert.StartsWith("Si es una emergencia, llama ya al *2200 0000*", h.Sent[0]);
    }

    [Fact]
    public async Task ATapIsStillServedWhileThePatientWaitsForAPerson()
    {
        Assert.Equal("human", (await h.Fresh()).Status);

        await Say("MISCITAS");

        Assert.Contains("No tienes citas", Assert.Single(h.Sent));
        Assert.Equal("human", (await h.Fresh()).Status); // still in the team's inbox
    }

    [Fact]
    public async Task AnHourChosenWhileWaitingIsBookedWhenThePatientConfirms()
    {
        // Criterio 62: la tarjeta salió durante la espera; antes su Confirmar no hacía nada y el paciente quedaba sin respuesta.
        var doctor = Guid.NewGuid(); var start = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(5).AddHours(15), TimeSpan.Zero);
        var hospital = h.Hospital(availability: new { clinicalDayFrom = "", clinicalDayTo = "", maxDaysPerQuery = 31, rollState = "open", professionals = new[] { new { clinicianId = doctor, clinicianName = "Dra. Sintética Rivas", placeName = "Consultorio 1", defaultDurationMinutes = 30, days = new[] { new { clinicalDay = "", state = "open", takenSlotCount = 0, utcOffset = "-06:00", slots = new[] { new { slotId = "a", startsAt = start, durationMinutes = 30, takenBy = 0, offered = true } } } } } } });
        async Task Tap(string text) { await h.Say("patient", text); await h.Runtime(NoModel, h.Sender(), hospital).Run(h.Job, CancellationToken.None); }

        await Tap("AGENDAR"); await Tap(AgentHarness.Options(h.Interactive[^1])[0].Id);
        await Tap(AgentHarness.Options(h.Interactive[^1])[0].Id); // Confirmar

        Assert.Equal("/v1/agenda", Assert.Single(h.HospitalWrites));
        Assert.Contains("quedó agendada", h.Sent[^1]);
        Assert.Equal("human", (await h.Fresh()).Status);
    }

    [Fact]
    public async Task TheNoticeOffersOnlyWhatTheHospitalMenuShows()
    {
        // Lo que el hospital ocultó en su menú (aquí, la receta) tampoco aparece en el aviso de espera.
        var tenant = await h.Db.Tenants.SingleAsync(t => t.Id == h.Scope.Id); tenant.Attention = new Attention(Menu: ["AGENDAR", "PERSONA"]).Write(); await h.Db.SaveChangesAsync();
        await Wait(TimeSpan.FromMinutes(11));

        await Say("¿Hola? ¿Hay alguien?");

        Assert.Equal(["AGENDAR"], AgentHarness.Options(h.Interactive[^1]).Select(o => o.Id));
    }

    [Fact]
    public async Task FreeTextAfterTenMinutesGetsOneNoticeAndRaisesThePriority()
    {
        await Wait(TimeSpan.FromMinutes(11));

        await Say("¿Hola? ¿Hay alguien?");

        var notice = Assert.Single(h.Sent);
        Assert.Contains("sigue con el equipo", notice); Assert.Contains("2200 0000", notice);
        Assert.Equal(["AGENDAR", "MISCITAS", "RECETA"], AgentHarness.Options(h.Interactive[^1]).Select(o => o.Id));
        var conversation = await h.Fresh(); Assert.Equal("human", conversation.Status); Assert.Equal("high", conversation.Priority);
        Assert.Single(await h.Db.Activities.Where(a => a.ConversationId == h.Conversation.Id && a.Kind == "waiting_notice").ToListAsync());

        await Say("Sigo esperando.");
        Assert.Single(h.Sent); // said once, not on every message
    }

    [Fact]
    public async Task FreeTextRightAfterTheHandoffIsLeftForThePerson()
    {
        await Say("Es sobre el resultado de mi examen.");

        Assert.Empty(h.Sent);
        Assert.Equal("normal", (await h.Fresh()).Priority);
    }

    [Fact]
    public async Task OnceAPersonAnswersTheAgentStaysSilent()
    {
        await h.Say("human", "Hola, soy de recepción. Ya reviso tu consulta."); await Wait(TimeSpan.FromMinutes(30));

        await Say("MISCITAS"); await Say("¿Sigues ahí?");

        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task AConversationThePeopleTookIsNeverAnswered()
    {
        h.Db.Activities.Add(new Activity { TenantId = h.Scope.Id, ConversationId = h.Conversation.Id, ContactId = h.Contact.Id, Kind = "handoff", Actor = "Recepcionista Sintética", ActorRole = "receptionist", ActorSubject = "staff-1", Body = "Atención humana activada." });
        await h.Db.SaveChangesAsync(); await Wait(TimeSpan.FromMinutes(30));

        await Say("MISCITAS"); await Say("¿Hay alguien?");

        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task AnEmergencyWhileWaitingStillGetsThePhone()
    {
        await Say("Creo que tomé una sobredosis de mis pastillas.");

        var message = Assert.Single(h.Sent);
        Assert.Contains("emergencia", message); Assert.Contains("2200 0000", message);
        Assert.Equal("human", (await h.Fresh()).Status);
    }

    /// <summary>A01: a message the webhook lost, recovered into this conversation now (it was written ten minutes ago).</summary>
    async Task Recovered()
    {
        h.Contact.PhoneHash = Rules.PhoneHash(h.Contact.Phone, "synthetic-phone-key"); await h.Db.SaveChangesAsync();
        var config = h.Config(new() { ["PHONE_HASH_KEY"] = "synthetic-phone-key" });
        var kapso = new Recepcion.Integrations.KapsoClient(new HttpClient(new AgentHarness.Fake(_ => Task.FromResult(MessageRecoveryTests.Page([MessageRecoveryTests.Item("wamid.rec-wait", DateTimeOffset.UtcNow.AddMinutes(-10), "¿Me pueden ayudar?", phone: h.Contact.Phone)])))), config);
        await MessageRecovery.Run(h.Db, h.Scope, kapso, config, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, CancellationToken.None);
        Assert.True(await h.Db.Messages.AnyAsync(x => x.ExternalId == "wamid.rec-wait"));
    }

    [Fact]
    public async Task A01_a_recovered_message_does_not_end_the_wait_an_emergency_still_gets_the_phone()
    {
        // A01 I-1: recovery into a conversation the agent handed over must leave it «waiting» (criterio 64), not silence it.
        await Recovered();

        await Say("Creo que tomé una sobredosis de mis pastillas.");

        var message = Assert.Single(h.Sent);
        Assert.Contains("emergencia", message); Assert.Contains("2200 0000", message);
        Assert.Equal("human", (await h.Fresh()).Status);
    }

    [Fact]
    public async Task A01_a_recovered_message_does_not_reopen_the_wait_of_a_conversation_the_people_took()
    {
        h.Db.Activities.Add(new Activity { TenantId = h.Scope.Id, ConversationId = h.Conversation.Id, ContactId = h.Contact.Id, Kind = "handoff", Actor = "Recepcionista Sintética", ActorRole = "receptionist", ActorSubject = "staff-1", Body = "Atención humana activada." });
        await h.Db.SaveChangesAsync(); await Recovered();

        await Say("Creo que tomé una sobredosis de mis pastillas."); await Say("¿Hay alguien?");

        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task A01_after_a_recovery_a_tap_is_still_served_while_waiting()
    {
        // Criterio 62 after a recovery in a conversation the agent handed over.
        await Recovered();

        await Say("MISCITAS");

        Assert.Contains("No tienes citas", Assert.Single(h.Sent));
        Assert.Equal("human", (await h.Fresh()).Status);
    }

    [Fact]
    public async Task A01_after_a_recovery_free_text_still_gets_the_wait_notice_and_the_priority()
    {
        // Criterio 63 after a recovery in a conversation the agent handed over.
        await Wait(TimeSpan.FromMinutes(11)); await Recovered();

        await Say("¿Hola? ¿Hay alguien?");

        var notice = Assert.Single(h.Sent); Assert.Contains("sigue con el equipo", notice); Assert.Contains("2200 0000", notice);
        var conversation = await h.Fresh(); Assert.Equal(("human", "high"), (conversation.Status, conversation.Priority));
    }

    [Theory]
    [InlineData("agent", "open")]
    [InlineData("agent", "closed")]
    public async Task M11_after_a_recovery_hands_an_agent_conversation_over_an_emergency_still_gets_the_phone(string status, string state)
    {
        // docs/a01-recuperar-mensajes.md M-11 (asumida 2026-11-17): the recovery's handoff opens the same wait as the agent's (criterios 62–64).
        await h.Db.Entry(h.Conversation).ReloadAsync(); h.Conversation.Status = status; h.Conversation.State = state;
        h.Db.Activities.Add(new Activity { TenantId = h.Scope.Id, ConversationId = h.Conversation.Id, ContactId = h.Contact.Id, Kind = "handoff", Actor = "Recepción Sintética", ActorRole = "reception", ActorSubject = "staff-1", Body = "Atención automática reanudada." });
        await h.Db.SaveChangesAsync(); await Recovered();
        var recovered = await h.Fresh(); Assert.Equal(("human", "open"), (recovered.Status, recovered.State));

        await Say("Creo que tomé una sobredosis de mis pastillas.");

        var message = Assert.Single(h.Sent);
        Assert.Contains("emergencia", message); Assert.Contains("2200 0000", message);
        Assert.Equal("human", (await h.Fresh()).Status);
    }
}
