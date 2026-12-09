using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Recepcion;
using Xunit;

/// <summary>docs/reception-agent.md, criterios 47–51: what the agent does can be followed afterwards, in the CRM's
/// history and in Hospital's audit, and the patient is treated by name.</summary>
public sealed class AgentTraceTests : IAsyncLifetime
{
    readonly AgentHarness h = new();
    public Task InitializeAsync() => h.Start();
    public Task DisposeAsync() => h.DisposeAsync().AsTask();
    static readonly AgentHarness.Fake NoModel = new(_ => throw new InvalidOperationException("The model must not be consulted"));
    Task<List<Activity>> Trail() => h.Db.Activities.Where(a => a.ConversationId == h.Conversation.Id).OrderBy(a => a.CreatedAt).ToListAsync();
    async Task Say(string text, HttpMessageHandler? hospital = null) { await h.Say("patient", text); await h.Runtime(NoModel, h.Sender(), hospital).Run(h.Job, CancellationToken.None); }

    [Fact]
    public async Task BookingIsTraceableInTheCrmAndInHospital()
    {
        await h.Link();
        var doctor = Guid.NewGuid(); var appointment = Guid.NewGuid(); var start = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3).AddHours(15), TimeSpan.Zero); var callers = new List<string>();
        var hospital = new AgentHarness.Fake(request =>
        {
            callers.Add(request.Headers.UserAgent.ToString());
            var path = request.RequestUri!.AbsolutePath;
            if (path.StartsWith("/v1/patients/")) return Task.FromResult(AgentHarness.Json(new { patientId = h.Contact.PatientId, phone = h.Contact.Phone }));
            if (path == "/v1/agenda/booking-options") return Task.FromResult(AgentHarness.Json(new { clinicalDayFrom = "", clinicalDayTo = "", maxDaysPerQuery = 31, rollState = "open", professionals = new[] { new { clinicianId = doctor, clinicianName = "Dra. Sintética Rivas", placeName = "Consultorio 1", defaultDurationMinutes = 30, days = new[] { new { clinicalDay = "", state = "open", takenSlotCount = 0, utcOffset = "-06:00", slots = new[] { new { slotId = "a", startsAt = start, durationMinutes = 30, takenBy = 0, offered = true } } } } } } }));
            return Task.FromResult(AgentHarness.Json(new { appointmentId = appointment, status = "booked", overlaps = false }));
        });

        await Say($"CITA {start.ToOffset(TimeSpan.FromHours(-6)):yyyy-MM-ddTHH:mm:sszzz} {doctor} 30 Dra. Sintética Rivas", hospital);
        await Say("Sí", hospital);

        // CRM: what was booked, with whom, and the reference that finds it in Hospital.
        var booked = (await Trail()).Single(a => a.Kind == "appointment").Body;
        Assert.Contains("a las 09:00", booked); Assert.Contains("Dra. Sintética Rivas", booked); Assert.Contains(appointment.ToString(), booked);
        Assert.Contains(await Trail(), a => a.Kind == "agent_tool" && a.Body.StartsWith("Herramienta: propose_action."));
        // Hospital: every call says it came from the WhatsApp agent and from which conversation (Hospital stores the User-Agent as origin_agent).
        Assert.NotEmpty(callers);
        Assert.All(callers, caller => { Assert.Contains("Recepcion-AgenteWhatsApp", caller); Assert.Contains(h.Conversation.Id.ToString(), caller); });
    }

    [Fact]
    public async Task MenuActionsLeaveTheSameTrailAsTheAgentsOwn()
    {
        await h.Link();
        var prescription = Guid.NewGuid();
        var hospital = h.Hospital(new { prescriptionId = prescription, patientId = h.Contact.PatientId, encounterId = Guid.NewGuid(), state = "signed", signedAt = DateTimeOffset.UtcNow, contentWithheld = false, lines = Array.Empty<object>() },
            availability: new { clinicalDayFrom = "", clinicalDayTo = "", maxDaysPerQuery = 31, rollState = "open", professionals = Array.Empty<object>() });

        await Say("RECETA", hospital);
        await Say("AGENDAR", hospital);

        var trail = await Trail();
        Assert.Contains(prescription.ToString(), trail.Single(a => a.Kind == "prescription_delivered").Body); // which prescription went out
        Assert.Contains(trail, a => a.Kind == "agent_tool" && a.Body.StartsWith("Herramienta: hospital_availability."));
    }

    [Fact]
    public async Task RegistrationFormInProgressNeverShowsInTheHistory()
    {
        var hour = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3).AddHours(15), TimeSpan.Zero).ToOffset(TimeSpan.FromHours(-6)).ToString("yyyy-MM-ddTHH:mm:sszzz");
        await Say($"CITA {hour} {Guid.NewGuid()} 30 Dra. Sintética Rivas");
        Assert.Contains(hour, Assert.Single(await h.Pending("intake")).Body); // the form is open and holds the hour
        await Say("Ana Sintética"); await Say("López Prueba");

        var feed = ((Microsoft.AspNetCore.Http.HttpResults.Ok<ActivityFeedPage>)await ActivityFeed.Read(h.Db, h.Scope, null, null, null, null, h.Conversation.Id, null, null, 1, CancellationToken.None)).Value!;
        Assert.DoesNotContain(feed.Items, item => item.Kind.StartsWith("intake") || item.Body.Contains("Sintética") || item.Body.Contains("givenNames"));
        Assert.DoesNotContain(feed.Items, item => item.Body.Contains(hour[..16])); // nor the hour chosen with it (agent-slot-first INV-T-5)
        Assert.Contains(feed.Items, item => item.Body == "Inicio del registro guiado: completado."); // that it started is history; what was typed is not
    }

    [Fact]
    public async Task RegisteringNamesTheContactAndPointsToTheHospitalRecord()
    {
        var patient = Guid.NewGuid();
        var hospital = new AgentHarness.Fake(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/patients") return Task.FromResult(AgentHarness.Json(new { created = true, patientId = patient, duplicateCandidates = Array.Empty<object>() }));
            if (path.StartsWith("/v1/patients/")) return Task.FromResult(AgentHarness.Json(new { patientId = patient, givenNames = "Ana Sintética", familyNames = "López Prueba", phone = h.Contact.Phone }));
            return Task.FromResult(AgentHarness.Json(new { clinicalDayFrom = "", clinicalDayTo = "", maxDaysPerQuery = 31, rollState = "open", professionals = Array.Empty<object>() }));
        });
        // Registering without having chosen an hour: the agent opens the form, the rest needs no model.
        await h.Runtime(h.Model(AgentHarness.ToolCall("start_registration", new { }), AgentHarness.Reply("Ok")), h.Sender(), hospital).Run(h.Job, CancellationToken.None);
        Assert.Single(await h.Pending("intake"));
        foreach (var text in new[] { "Ana Sintética", "López Prueba", "12/03/1990", "Femenino", "Carlos Sintético", "Hermano", "7000 0001", "Sí" }) await Say(text, hospital);

        await h.Db.Entry(h.Contact).ReloadAsync();
        Assert.Equal("Ana Sintética López Prueba", h.Contact.Name); // the CRM shows who the person said they are, not the WhatsApp profile name
        Assert.Contains(patient.ToString(), (await Trail()).Single(a => a.Kind == "patient_registered").Body);
        Assert.StartsWith("Listo, Ana", h.Sent[^1]);
        Assert.Empty(await h.Pending("intake")); // the finished form is gone, not archived
    }

    [Theory]
    [InlineData("Ana Sintética", "¡Hola, Ana!")]
    [InlineData("Paciente", "¡Hola!")]            // the placeholder the webhook uses when WhatsApp gives no name
    [InlineData("🔥 Promo 24/7 🔥", "¡Hola!")]    // a profile name that is not a person's name
    public async Task GreetingUsesTheNameOnlyWhenItIsOne(string contactName, string opening)
    {
        h.Contact.Name = contactName; await h.Db.SaveChangesAsync();

        await Say("Hola");

        Assert.StartsWith(opening, h.Sent[^1]);
    }

    [Fact]
    public async Task TheFormThanksByName()
    {
        await Say($"CITA {new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3).AddHours(15), TimeSpan.Zero).ToOffset(TimeSpan.FromHours(-6)):yyyy-MM-ddTHH:mm:sszzz} {Guid.NewGuid()} 30 Dra. Sintética Rivas");
        Assert.Single(await h.Pending("intake"));
        await Say("Ana Sintética");

        Assert.StartsWith("Gracias, Ana.", h.Sent[^1]);
    }

    // docs/agent-trail.md, S1. The trail of one conversation (criterion 1), in words reception reads (2), read without leaving a mark (11).
    static async Task<ActivityFeedPage> Feed(CrmDb db, TenantScope scope, Guid conversation) => ((Microsoft.AspNetCore.Http.HttpResults.Ok<ActivityFeedPage>)await ActivityFeed.Read(db, scope, null, null, null, null, conversation, null, null, 1, CancellationToken.None)).Value!;

    [Fact]
    public async Task TheTrailHoldsOnlyThisConversationAndNothingOfAnotherTenant()
    {
        var number = new Channel { TenantId = h.Scope.Id, Name = "Otro número", PhoneNumberId = Guid.NewGuid().ToString("N"), Enabled = true }; h.Db.Add(number);
        var other = new Conversation { TenantId = h.Scope.Id, ChannelId = number.Id, ContactId = h.Contact.Id, Status = "human" }; h.Db.Add(other); await h.Db.SaveChangesAsync();
        h.Db.Activities.Add(new Activity { TenantId = h.Scope.Id, ConversationId = h.Conversation.Id, ContactId = h.Contact.Id, Kind = "note", Actor = "Ana", ActorRole = "agent", Body = "aquí" });
        h.Db.Activities.Add(new Activity { TenantId = h.Scope.Id, ConversationId = other.Id, ContactId = h.Contact.Id, Kind = "note", Actor = "Ana", ActorRole = "agent", Body = "en la otra" });
        await h.Db.SaveChangesAsync();
        await using var foreign = new AgentHarness(); await foreign.Start();
        foreign.Db.Activities.Add(new Activity { TenantId = foreign.Scope.Id, ConversationId = foreign.Conversation.Id, Kind = "note", Actor = "Ana", ActorRole = "agent", Body = "ajena" }); await foreign.Db.SaveChangesAsync();

        var mine = await Feed(h.Db, h.Scope, h.Conversation.Id);
        Assert.Contains(mine.Items, i => i.Body == "aquí"); Assert.DoesNotContain(mine.Items, i => i.Body == "en la otra" || i.Body == "ajena");
        Assert.All(mine.Items, i => Assert.Equal(h.Conversation.Id, i.ConversationId));
        Assert.Equal(0, (await Feed(h.Db, h.Scope, foreign.Conversation.Id)).Total); // another tenant's id: no rows, never a refusal
    }

    [Theory]
    [InlineData("handoff"), InlineData("record_note"), InlineData("hospital_availability"), InlineData("my_appointments"), InlineData("my_prescriptions"), InlineData("get_prescription"), InlineData("send_prescription"), InlineData("send_latest_prescription"),
     InlineData("propose_action"), InlineData("propose_registration"), InlineData("start_registration"), InlineData("remember"), InlineData("recall"), InlineData("hospital_services"), InlineData("hospital_contact"), InlineData("hospital_disciplines"),
     InlineData("hospital_agreement"), InlineData("herramienta_que_no_existe")]
    public void EveryStepOfTheAgentReadsInReceptionsWordsNeverAsATool(string tool)
    {
        foreach (var outcome in new[] { "completado", "requiere revisión" })
        {
            var shown = ActivityFeed.DisplayBody(new Activity { Kind = "agent_tool", Body = $"Herramienta: {tool}. Resultado: {outcome}." });
            Assert.DoesNotContain("Herramienta", shown); Assert.DoesNotContain(tool, shown);
            Assert.EndsWith(outcome == "completado" ? ": completado." : ": requiere revisión.", shown);
        }
    }

    // OQ-12 (docs/agent-trail.md, asumida 2026-11-17): reception reads no Hospital reference nor error type; the stored row keeps them.
    [Fact]
    public void OQ12_reception_reads_no_hospital_reference_nor_error_type_and_the_stored_row_keeps_them()
    {
        var reference = Guid.NewGuid(); var orphan = Guid.NewGuid();
        foreach (var (kind, body, shown) in new[] {
            ("appointment", $"Cita agendada en Hospital: lunes a las 09:00 con Dra. Sintética Rivas. Confirmada por el paciente en WhatsApp. Referencia Hospital: {reference}.", "Cita agendada en Hospital: lunes a las 09:00 con Dra. Sintética Rivas. Confirmada por el paciente en WhatsApp."),
            ("patient_registered", $"Paciente registrado en Hospital por WhatsApp, con confirmación del paciente. Referencia Hospital: {reference}.", "Paciente registrado en Hospital por WhatsApp, con confirmación del paciente."),
            ("prescription_delivered", $"Receta emitida entregada por WhatsApp. Referencia Hospital: {reference}.", "Receta emitida entregada por WhatsApp."),
            ("handoff", $"Cita registrada con un solapamiento. Recepción debe verificar la disponibilidad. Referencia Hospital: {reference}.", "Cita registrada con un solapamiento. Recepción debe verificar la disponibilidad."),
            ("handoff", $"La operación de agenda necesita conciliación. Comprueba el hospital antes de repetirla. Referencia Hospital: {reference}. Hospital creó un expediente que no se pudo verificar ni vincular: revísalo antes de registrar de nuevo. Referencia Hospital: {orphan}.",
                "La operación de agenda necesita conciliación. Comprueba el hospital antes de repetirla. Hospital creó un expediente que no se pudo verificar ni vincular: revísalo antes de registrar de nuevo."),
            ("agent_provider", "Ningún proveedor de IA respondió (InvalidOperationException). Conversación pasada a una persona.", "Ningún proveedor de IA respondió. Conversación pasada a una persona."),
            ("agent_provider", "Ningún proveedor de IA respondió (429). Conversación pasada a una persona.", "Ningún proveedor de IA respondió. Conversación pasada a una persona.") })
        {
            var row = new Activity { Kind = kind, ActorRole = kind == "agent_provider" ? "system" : "agent_ai", Body = body };
            Assert.Equal(shown, ActivityFeed.DisplayBody(row));
            Assert.Equal(body, row.Body); // presentation only: the stored text is untouched
        }
    }

    [Fact]
    public async Task OQ12_what_the_model_wrote_is_shown_labelled_as_the_agents_and_kept_whole()
    {
        await h.Runtime(h.Model(AgentHarness.ToolCall("handoff", new { reason = "Pregunta por un cambio de dosis" }), AgentHarness.Reply("Ok")), h.Sender()).Run(h.Job, CancellationToken.None);
        var offer = (await Trail()).Single(a => a.Kind == "handoff_offer");
        Assert.Equal("Motivo del agente: Pregunta por un cambio de dosis", ActivityFeed.DisplayBody(offer));
        Assert.Contains("Pregunta por un cambio de dosis", offer.Body);
        // A note the model recorded reads as the agent's; a person's note reads as written.
        Assert.Equal("Nota del agente: Prefiere la tarde", ActivityFeed.DisplayBody(new Activity { Kind = "note", ActorRole = "agent_ai", Body = "Prefiere la tarde" }));
        Assert.Equal("Prefiere la tarde", ActivityFeed.DisplayBody(new Activity { Kind = "note", ActorRole = "reception", Body = "Prefiere la tarde" }));
    }

    [Fact]
    public async Task OpeningTheTrailWritesNothing()
    {
        h.Db.Activities.Add(new Activity { TenantId = h.Scope.Id, ConversationId = h.Conversation.Id, ContactId = h.Contact.Id, Kind = "agent_tool", Actor = "Agente", ActorRole = "agent_ai", Body = "Herramienta: recall. Resultado: completado." }); await h.Db.SaveChangesAsync();
        async Task<(int, int, long)> Marks() { await using var db = h.NewContext(); return (await db.Activities.CountAsync(), await db.Audits.CountAsync(), (await db.Conversations.AsNoTracking().SingleAsync(c => c.Id == h.Conversation.Id)).Revision); }
        var before = await Marks();

        Assert.NotEmpty((await Feed(h.Db, h.Scope, h.Conversation.Id)).Items);

        Assert.Equal(before, await Marks());
    }

    /// <summary>RB-3 (docs/backend-ola37.md): a step that belongs to a message (the response ConversationService.Send records) publishes that
    /// message's id, and nothing else of it; a step without one publishes null.</summary>
    [Fact]
    public async Task RB3_a_step_publishes_the_message_it_belongs_to()
    {
        var reply = await h.Say("agent", "Le comparto los horarios.");
        h.Db.Activities.Add(new Activity { TenantId = h.Scope.Id, ConversationId = h.Conversation.Id, ContactId = h.Contact.Id, MessageId = reply.Id, Kind = "response", Actor = "Agente", ActorRole = "agent_ai", Body = "Respuesta al paciente por WhatsApp." });
        h.Db.Activities.Add(new Activity { TenantId = h.Scope.Id, ConversationId = h.Conversation.Id, ContactId = h.Contact.Id, Kind = "note", Actor = "Recepción", ActorRole = "agent", Body = "Nota sintética" });
        await h.Db.SaveChangesAsync();

        var items = (await Feed(h.Db, h.Scope, h.Conversation.Id)).Items;

        Assert.Equal(reply.Id, items.Single(i => i.Kind == "response").MessageId);
        Assert.Null(items.Single(i => i.Kind == "note").MessageId);
        Assert.DoesNotContain("Le comparto", JsonSerializer.Serialize(items));
    }
}
