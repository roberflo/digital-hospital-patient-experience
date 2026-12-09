using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Recepcion;
using Xunit;

/// <summary>docs/agent-menores.md MEN-9…MEN-19: a guardian registers their child, chooses «para quién» an appointment is, sees and changes the
/// child's appointments, and gets nothing clinical of the child. Hospital is a double; synthetic people only.</summary>
public sealed class AgentDependentsTests : IAsyncLifetime
{
    readonly AgentHarness h = new();
    // The flows below are the ones behind the D4 switch: they run with it on. The switch's default, off, is tested at the end of this file.
    public async Task InitializeAsync() { await h.Start(); await h.Link(); await Switch(true); }
    async Task Switch(bool on, string unregistered = "register") { (await h.Db.Tenants.SingleAsync(t => t.Id == h.Scope.Id)).Attention = new Attention(Unregistered: unregistered, Dependents: on).Write(); await h.Db.SaveChangesAsync(); }
    public Task DisposeAsync() => h.DisposeAsync().AsTask();
    static readonly AgentHarness.Fake NoModel = new(_ => throw new InvalidOperationException("The model must not be consulted"));

    readonly Guid child = Guid.NewGuid(), newChild = Guid.NewGuid(), doctor = Guid.NewGuid(), childAppointment = Guid.NewGuid(), ownAppointment = Guid.NewGuid();
    readonly DateTimeOffset start = new(DateTime.UtcNow.Date.AddDays(3).AddHours(15), TimeSpan.Zero);
    bool rights = true, duplicate; string discipline = "dentistry";
    readonly List<(string Method, string Path, string Body)> calls = [];
    IEnumerable<(string Method, string Path, string Body)> Writes => calls.Where(c => c.Method != "GET");

    AgentHarness.Fake Hospital() => new(async request =>
    {
        var path = request.RequestUri!.AbsolutePath; var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync();
        calls.Add((request.Method.Method, path + request.RequestUri.Query, body));
        if (path == $"/v1/patients/{child}" || path == $"/v1/patients/{newChild}") return AgentHarness.Json(new { patientId = path.EndsWith(child.ToString()) ? child : newChild, givenNames = path.EndsWith(child.ToString()) ? "Luis Sintético" : "Ana Sintética", familyNames = "Prueba", birthDate = "2015-05-03", phone = (string?)null, guardianRightsApply = rights, guardians = new[] { new { fullName = "Marta Sintética", relationship = "madre", phone = "+" + h.Contact.Phone } } });
        if (path.StartsWith("/v1/patients/")) return AgentHarness.Json(new { patientId = h.Contact.PatientId, givenNames = "Marta", familyNames = "Sintética", phone = h.Contact.Phone });
        if (path == "/v1/patients") { var created = AgentHarness.Json(new { created = !duplicate, patientId = duplicate ? (Guid?)null : newChild }); created.StatusCode = HttpStatusCode.Created; return created; }
        if (path.EndsWith("/earlier")) return AgentHarness.Json(new { exists = false });
        if (path == "/v1/clinic/clinician-disciplines") return AgentHarness.Json(new { clinicians = new[] { new { clinicianId = doctor, discipline } } });
        if (path.StartsWith("/v1/agenda/patients/"))
            return AgentHarness.Json(new { rows = path.Contains(child.ToString()) ? new[] { Row(childAppointment, 4) } : new[] { Row(ownAppointment, 2) } });
        if (path == "/v1/agenda/booking-options") return AgentHarness.Json(new { clinicalDayFrom = "", clinicalDayTo = "", maxDaysPerQuery = 31, rollState = "open", professionals = new[] { new { clinicianId = doctor, clinicianName = "Dra. Sintética Rivas", placeName = "", defaultDurationMinutes = 30, days = new[] { new { clinicalDay = "", state = "open", takenSlotCount = 0, utcOffset = "-06:00", slots = new[] { new { slotId = "a", startsAt = start, durationMinutes = 30, takenBy = 0, offered = true } } } } } } });
        if (request.Method == HttpMethod.Get && Guid.TryParse(path["/v1/agenda/".Length..], out var one))
            return AgentHarness.Json(new { appointmentId = one, patientId = Guid.Parse(System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["patientId"]!), visitKind = "follow-up", status = "booked" });
        if (path.StartsWith("/v1/agenda")) return AgentHarness.Json(new { appointmentId = Guid.NewGuid(), status = "booked", overlaps = false });
        return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
    });
    object Row(Guid id, int days) => new { appointmentId = id, clinicianId = doctor, clinicianName = "Dra. Sintética Rivas", scheduledStart = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(days).AddHours(15), TimeSpan.Zero), durationMinutes = 30, status = "booked" };

    async Task LinkChild() { h.Db.ContactDependents.Add(new ContactDependent { TenantId = h.Scope.Id, ContactId = h.Contact.Id, PatientId = child, Source = "staff", LinkedBy = "recepcion-sintetica" }); await h.Db.SaveChangesAsync(); }
    async Task<string> Tap(string text, HttpMessageHandler? model = null) { await h.Say("patient", text); await h.Runtime(model ?? NoModel, h.Sender(), Hospital()).Run(h.Job, CancellationToken.None); return h.Sent[^1]; }
    List<(string Id, string Title)> Options() => AgentHarness.Options(h.Interactive[^1]);
    string Slot => $"CITA {start.ToOffset(TimeSpan.FromHours(-6)):yyyy-MM-ddTHH:mm:sszzz} {doctor:D} 30 Dra. Sintética Rivas";

    [Fact]
    public async Task AChildsAppointmentAsksForWhomFirstAndKeepsTheHour()
    {
        await LinkChild();
        Assert.Equal("¿Para quién es la cita?", await Tap("AGENDAR"));
        Assert.Equal([("PARA YO", "Para mí"), ("PARA D1", "Luis"), ("PARA NUEVO", "Otro niño o niña")], Options());
        Assert.Equal("list", h.Interactive[^1].GetProperty("type").GetString()); // MEN-12: as a list

        // An hour tapped before choosing keeps the hour: the question comes first, then the card for the one chosen.
        Assert.Equal("¿Para quién es la cita?", await Tap(Slot));
        var card = await Tap("PARA D1");
        Assert.StartsWith("Cita de *Luis*: ", card);
        Assert.Contains(", con Dra. Sintética Rivas", card);
    }

    [Fact]
    public async Task ADependentsProposalNamesTheChildAndReverifiesOnConfirm()
    {
        await LinkChild();
        await Tap("AGENDAR"); await Tap("PARA D1");
        Assert.Contains("Hay espacio", h.Sent[^1]);
        var card = await Tap(Slot);
        Assert.StartsWith("Cita de *Luis*: ", card);
        Assert.DoesNotContain("Motivo", card); // INV-M2: what the appointment is for is never repeated
        var proposal = Assert.Single(await h.Pending("proposal"));
        Assert.Contains(child.ToString(), proposal.Body); // the id the server chose, kept with the proposal
        var reads = calls.Count(c => c.Path.StartsWith($"/v1/patients/{child}"));

        var done = await Tap("CONFIRMAR " + proposal.Code);
        Assert.True(calls.Count(c => c.Path.StartsWith($"/v1/patients/{child}")) > reads); // verified again on confirming
        var booked = JsonDocument.Parse(Assert.Single(Writes).Body).RootElement;
        Assert.Equal((child, "first-visit"), (booked.GetProperty("patientId").GetGuid(), booked.GetProperty("visitKind").GetString())); // MEN-14: never the guardian's record
        Assert.Contains("la cita de *Luis* quedó agendada", done);
    }

    [Fact]
    public async Task AChildsAppointmentDoesNotOfferReminders()
    {
        await LinkChild();
        await Tap("AGENDAR"); await Tap("PARA D1"); await Tap(Slot);
        await Tap("CONFIRMAR " + Assert.Single(await h.Pending("proposal")).Code);
        Assert.DoesNotContain(h.Interactive, i => AgentHarness.Options(i).Any(o => o.Id == "ACTIVAR RECORDATORIOS")); // MEN-18
    }

    [Fact]
    public async Task AModelCanOnlyChooseAKeyTheServerIssued()
    {
        await LinkChild();
        var bodies = new List<string>(); var turn = 0;
        var model = new AgentHarness.Fake(async request =>
        {
            bodies.Add(await request.Content!.ReadAsStringAsync());
            return ++turn switch
            {
                1 => AgentHarness.ToolCall("propose_action", new { action = "create", doctorId = doctor.ToString(), startsAt = start.ToString("O"), durationMinutes = 30, forKey = "D7" }),
                2 => AgentHarness.ToolCall("propose_action", new { action = "create", doctorId = doctor.ToString(), startsAt = start.ToString("O"), durationMinutes = 30, forKey = child.ToString() }),
                3 => AgentHarness.ToolCall("propose_action", new { action = "create", doctorId = doctor.ToString(), startsAt = start.ToString("O"), durationMinutes = 30 }),
                _ => AgentHarness.Reply("¿Para quién es la cita?"),
            };
        });
        await Tap("Quiero una cita para mi hijo el jueves", model);

        Assert.Contains("D1 = Luis", bodies[0]); // the key the server issued, with the first name only
        Assert.DoesNotContain(child.ToString(), bodies[0]);
        Assert.Contains("Esa clave no corresponde", bodies[1]);
        Assert.Contains("Esa clave no corresponde", bodies[2]); // an id is not a key
        Assert.Contains("No consta para", bodies[3]);
        Assert.Empty(await h.Pending("proposal"));
        Assert.Empty(Writes);
    }

    [Fact]
    public async Task AChildsAppointmentIsNeverBookedUnderTheWritersRecord()
    {
        // Revisión ronda 2 (Important): with no child linked, «a mi hijo» + forKey YO made the card on the parent's own record.
        var bodies = new List<string>(); var turn = 0;
        var model = new AgentHarness.Fake(async request =>
        {
            bodies.Add(await request.Content!.ReadAsStringAsync());
            return ++turn switch
            {
                1 => AgentHarness.ToolCall("propose_action", new { action = "create", doctorId = doctor.ToString(), startsAt = start.ToString("O"), durationMinutes = 30, forKey = "YO" }),
                2 => AgentHarness.ToolCall("propose_action", new { action = "create", doctorId = doctor.ToString(), startsAt = start.ToString("O"), durationMinutes = 30 }),
                3 => AgentHarness.ToolCall("propose_action", new { action = "cancel", appointmentId = ownAppointment.ToString(), forKey = "YO" }),
                _ => AgentHarness.Reply("¿Lo registro?"),
            };
        });
        await Tap("Agéndele una cita a mi hijo mañana, por favor.", model);

        // Each of the three calls was refused, and the refusal sends the model to register the child.
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(bodies[^1], "nunca a nombre de quien escribe").Count);
        Assert.Contains("No hay ningún hijo o hija vinculado: ofrece registrarlo con start_registration", bodies[1]);
        Assert.Empty(await h.Pending("proposal"));
        Assert.Empty(Writes);
    }

    // Revisión ronda 3 (Important): the hours went out for «mi hijo» and the tap made the parent's own card, or opened the parent's own form.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnHourTappedAfterAskingForAChildOpensTheChildsFormNeverTheWriters(bool hasRecord)
    {
        if (!hasRecord) { h.Contact.PatientId = null; await h.Db.SaveChangesAsync(); }
        var model = h.Model(AgentHarness.ToolCall("hospital_availability", new { date = start.ToString("yyyy-MM-dd") }), AgentHarness.Reply("Hay espacio el jueves. Elige una hora."));
        await Tap("Quiero agendar una cita para mi hijo", model);
        Assert.Contains(Options(), o => o.Id == Slot); // the hours still go out: the tap is what decides

        var sent = await Tap(Slot);

        Assert.StartsWith("Con gusto. Para registrar al niño o la niña", sent);
        Assert.DoesNotContain("Cita", sent); Assert.DoesNotContain("registrarte", sent);
        Assert.Empty(await h.Pending("proposal"));
        var form = JsonSerializer.Deserialize<JsonElement>(Assert.Single(await h.Pending("intake")).Body);
        Assert.True(form.GetProperty("guardian").GetBoolean());
        Assert.Equal(Slot, form.GetProperty("slot").GetString()); // the hour is kept for the child's card
        Assert.Empty(Writes);
    }

    // Revisión ronda 3 (Minor): «para mi hijo» in one turn and the hour in the next still never books under the writer.
    [Fact]
    public async Task AChildAskedForInAnEarlierTurnIsStillNotBookedUnderTheWriter()
    {
        await Tap("Quiero una cita para mi hijo", h.Model(AgentHarness.Reply("¿Para qué día?")));
        var bodies = new List<string>(); var turn = 0;
        var model = new AgentHarness.Fake(async request =>
        {
            bodies.Add(await request.Content!.ReadAsStringAsync());
            return ++turn == 1 ? AgentHarness.ToolCall("propose_action", new { action = "create", doctorId = doctor.ToString(), startsAt = start.ToString("O"), durationMinutes = 30, forKey = "YO" }) : AgentHarness.Reply("¿Lo registro?");
        });
        await Tap("mañana a las 10", model);

        Assert.Contains("nunca a nombre de quien escribe", bodies[1]);
        Assert.Empty(await h.Pending("proposal"));
    }

    [Fact]
    public async Task SayingItIsForTheWriterAfterAskingForAChildBooksForTheWriter()
    {
        await Tap("Quiero una cita para mi hijo", h.Model(AgentHarness.Reply("¿Para qué día?")));
        var model = h.Model(AgentHarness.ToolCall("propose_action", new { action = "create", doctorId = doctor.ToString(), startsAt = start.ToString("O"), durationMinutes = 30, forKey = "YO" }), AgentHarness.Reply("Listo"));

        await Tap("Mejor la cita es para mí", model);

        Assert.Single(await h.Pending("proposal"));
    }

    [Fact]
    public async Task AChildUnlinkedInTheCrmIsNotBookedFromAnOpenCard()
    {
        // Revisión ronda 2: the team unlinks the child while the card is open; Confirmar re-checked only Hospital, not the CRM link.
        await LinkChild();
        await Tap("AGENDAR"); await Tap("PARA D1"); await Tap(Slot);
        var code = Assert.Single(await h.Pending("proposal")).Code;
        h.Db.ContactDependents.RemoveRange(await h.Db.ContactDependents.ToListAsync()); await h.Db.SaveChangesAsync();

        Assert.StartsWith("Para las citas de *Luis*, recepción te ayuda.", await Tap("CONFIRMAR " + code));
        Assert.Empty(Writes);
    }

    [Fact]
    public async Task AModelProposalWithAnIssuedKeyIsForThatChild()
    {
        await LinkChild();
        var model = h.Model(AgentHarness.ToolCall("propose_action", new { action = "create", doctorId = doctor.ToString(), startsAt = start.ToString("O"), durationMinutes = 30, forKey = "D1" }), AgentHarness.Reply("Listo"));
        var card = await Tap("Quiero una cita para mi hijo", model);
        Assert.StartsWith("Cita de *Luis*: ", card);
        Assert.Contains(child.ToString(), Assert.Single(await h.Pending("proposal")).Body);
    }

    [Fact]
    public async Task AChildWhoTurnedEighteenIsNoLongerOffered()
    {
        await LinkChild();
        await Tap("AGENDAR"); await Tap("PARA D1"); await Tap(Slot);
        var code = Assert.Single(await h.Pending("proposal")).Code;
        rights = false; // Hospital: the guardian's rights ended today

        var refused = await Tap("CONFIRMAR " + code);
        // false is also a guardianship Hospital withdrew: the phone is told nothing about why, nor that the child can be written to.
        Assert.StartsWith("Para las citas de *Luis*, recepción te ayuda.", refused);
        Assert.DoesNotContain("mayor de edad", refused);
        Assert.Contains("PERSONA", h.Interactive[^1].ToString()); // with the offer of a person
        Assert.Empty(Writes);
        Assert.Single(await h.Db.ContactDependents.ToListAsync()); // the link stays, with its badge in the CRM

        Assert.DoesNotContain("¿Para quién", await Tap("AGENDAR")); // no longer offered: the patient's own booking, as without children
        Assert.DoesNotContain("Luis", await Tap("MISCITAS"));
    }

    [Theory]
    [InlineData("Mándame la receta de mi hijo", true)]
    [InlineData("Mándame la receta de Luis", true)] // revisión ronda 2: the child by the first name the context gives (D1 = Luis), not «mi hijo»
    [InlineData("la receta de luís porfa", true)]
    [InlineData("Mándame la receta de mi hijo", false)] // D4: MEN-17 stays closed with the switch off
    [InlineData("Mándame la receta de Luis", false)]
    public async Task NothingClinicalOfAChildLeavesThroughWhatsApp(string message, bool on)
    {
        await LinkChild(); await Switch(on);
        var model = h.Model(AgentHarness.ToolCall("send_latest_prescription", new { }), AgentHarness.ToolCall("my_prescriptions", new { }), AgentHarness.Reply("Eso no lo puedo enviar por aquí; recepción o el doctor te lo dan en la clínica."));
        await Tap(message, model);
        Assert.DoesNotContain(calls, c => c.Path.Contains("prescriptions"));
        Assert.Equal(0, h.Documents);
    }

    [Fact]
    public async Task MyAppointmentsIncludeTheChildrenWithTheirNames()
    {
        await LinkChild();
        await Tap("MISCITAS");
        var rows = h.Interactive[^1].GetProperty("action").GetProperty("sections")[0].GetProperty("rows").EnumerateArray().Select(r => (r.GetProperty("id").GetString(), r.GetProperty("description").GetString())).ToList();
        Assert.Equal([($"VERCITA {ownAppointment}", "Dra. Sintética Rivas"), ($"VERCITA {childAppointment}", "Luis · Dra. Sintética Rivas")], rows);
    }

    [Fact]
    public async Task CancellingAChildsAppointmentIsTwoTaps()
    {
        await LinkChild();
        var card = await Tap($"CANCELAR {childAppointment}");
        Assert.StartsWith("Cancelar la cita de *Luis*: ", card);
        await Tap("CONFIRMAR " + Assert.Single(await h.Pending("proposal")).Code);
        Assert.Equal($"/v1/agenda/{childAppointment}/cancel", Assert.Single(Writes).Path);
        Assert.Contains(calls, c => c.Path == $"/v1/agenda/{childAppointment}?patientId={child}"); // the child's appointment, checked as the child's
    }

    [Fact]
    public async Task AGuardianRegistersAChildWithoutBecomingTheirRecord()
    {
        await LinkChild(); var own = h.Contact.PatientId; var name = h.Contact.Name;
        await Tap("AGENDAR"); await Tap("PARA NUEVO");
        string card = ""; foreach (var answer in new[] { "Ana Sintética", "Prueba", "03/05/2015", "f", "Marta Sintética", "madre", "yo" }) card = await Tap(answer);
        Assert.Empty(Writes); // nothing reaches Hospital before the guardian confirms
        Assert.Equal("Registro de *Ana Sintética Prueba*, nacida el *3 de mayo de 2015*.\nTutor legal: *Marta Sintética* (madre), este número.\n\n¿Lo confirmo?", card);
        Assert.All(card.Split('\n'), line => Assert.True(line.Length <= 130)); // criterio 39

        await Tap("CONFIRMAR " + Assert.Single(await h.Pending("proposal")).Code);
        var sent = JsonDocument.Parse(Assert.Single(Writes, w => w.Path == "/v1/patients").Body).RootElement;
        Assert.Equal(JsonValueKind.Null, sent.GetProperty("phone").ValueKind); // the guardian's phone is never the child's own
        var guardian = Assert.Single(sent.GetProperty("guardians").EnumerateArray().ToList());
        Assert.Equal(("Marta Sintética", "madre", "+" + h.Contact.Phone), (guardian.GetProperty("fullName").GetString(), guardian.GetProperty("relationship").GetString(), guardian.GetProperty("phone").GetString()));
        var linked = await h.NewContext().ContactDependents.Where(d => d.Source == "whatsapp").SingleAsync();
        Assert.Equal(newChild, linked.PatientId);
        var contact = await h.NewContext().Contacts.SingleAsync(c => c.Id == h.Contact.Id);
        Assert.Equal((own, name), (contact.PatientId, contact.Name)); // INV-M5
        Assert.Contains("ya registré a *Ana*", h.Sent[^1]);
    }

    [Fact]
    public async Task AChildsRegistrationLeavesTheDeclaredGuardianForTheFirstVisit()
    {
        await LinkChild();
        await Tap("AGENDAR"); await Tap("PARA NUEVO");
        foreach (var answer in new[] { "Ana Sintética", "Prueba", "03/05/2015", "f", "Marta Sintética", "madre", "yo" }) await Tap(answer);
        await Tap("CONFIRMAR " + Assert.Single(await h.Pending("proposal")).Code);
        var note = Assert.Single(await h.Db.Activities.Where(a => a.Kind == "dependent_registered").ToListAsync());
        Assert.Equal($"Registro de menor por WhatsApp: tutor declarado *Marta Sintética (madre)*. Verificar DUI del tutor y partida de nacimiento del menor en la primera visita. Referencia Hospital: {newChild}.", note.Body);
    }

    [Fact]
    public async Task APossibleDuplicateChildIsNeverForcedAndReceptionIsOffered()
    {
        await LinkChild(); duplicate = true;
        await Tap("AGENDAR"); await Tap("PARA NUEVO");
        foreach (var answer in new[] { "Ana Sintética", "Prueba", "03/05/2015", "f", "Marta Sintética", "madre", "yo" }) await Tap(answer);
        await Tap("CONFIRMAR " + Assert.Single(await h.Pending("proposal")).Code);
        Assert.Contains(await h.Db.Activities.ToListAsync(), a => a.Kind == "handoff_offer" && a.Body.Contains("posible expediente"));
        Assert.Single(await h.Db.ContactDependents.ToListAsync()); // only Luis: nothing linked for Ana
        Assert.DoesNotContain(Writes, w => w.Path.StartsWith("/v1/agenda"));
    }

    [Fact]
    public async Task AHospitalThatRegistersAtTheDeskStillLetsTheGuardianBookALinkedChild()
    {
        await LinkChild();
        await Switch(true, "person");
        await Tap("AGENDAR"); await Tap("PARA NUEVO");
        Assert.Contains(await h.Db.Activities.ToListAsync(), a => a.Kind == "handoff_offer" && a.Body.StartsWith("Registro de un menor por WhatsApp")); // MEN-19
        Assert.Empty(await h.Pending("intake"));

        await Tap("AGENDAR"); await Tap("PARA D1");
        Assert.StartsWith("Cita de *Luis*: ", await Tap(Slot));
    }

    // agent-menores.md Riesgo 4 and OQ-M-5 (revisión 2026-12-09, hallazgo Important): the guardian's view was accepted for dentistry only.
    // In a hospital that is not only dental, a linked child is neither offered, listed nor changed over WhatsApp; the link stays in the CRM.
    [Fact]
    public async Task OutsideADentalOnlyHospitalNoChildIsOfferedOrListed()
    {
        await LinkChild(); discipline = "medicine";
        Assert.DoesNotContain("¿Para quién", await Tap("AGENDAR"));
        Assert.DoesNotContain("Luis", await Tap("MISCITAS"));
        Assert.DoesNotContain(h.Interactive, i => i.ToString().Contains(childAppointment.ToString()));
        Assert.DoesNotContain("Luis", await Tap($"CANCELAR {childAppointment}"));
        Assert.Empty(await h.Pending("proposal"));
        Assert.DoesNotContain(calls, c => c.Path.StartsWith($"/v1/agenda/patients/{child}"));
        Assert.Empty(Writes);
        Assert.Single(await h.Db.ContactDependents.ToListAsync());
    }

    // The limit of 8 (MEN-3) is asked again on Confirmar: a ninth child linked while the card waited is not registered.
    [Fact]
    public async Task ANinthChildIsNotRegisteredOnConfirm()
    {
        await LinkChild();
        await Tap("AGENDAR"); await Tap("PARA NUEVO");
        foreach (var answer in new[] { "Ana Sintética", "Prueba", "03/05/2015", "f", "Marta Sintética", "madre", "yo" }) await Tap(answer);
        for (var i = 1; i < ContactDependent.Max; i++) h.Db.ContactDependents.Add(new ContactDependent { TenantId = h.Scope.Id, ContactId = h.Contact.Id, PatientId = Guid.NewGuid(), Source = "staff", LinkedBy = "recepcion-sintetica" });
        await h.Db.SaveChangesAsync();

        await Tap("CONFIRMAR " + Assert.Single(await h.Pending("proposal")).Code);
        Assert.Empty(Writes);
        Assert.Contains(await h.Db.Activities.ToListAsync(), a => a.Kind == "handoff_offer" && a.Body.Contains($"ya tiene {ContactDependent.Max} dependientes"));
        Assert.Equal(ContactDependent.Max, await h.NewContext().ContactDependents.CountAsync());
    }

    // D4 (decisión del consejo 2026-12-08): «agenda de dependientes por WhatsApp» is off by default. Off, with a child linked, every way an
    // appointment for a child closes ends with reception, and never with a card on the writer's record.
    const string ToReception = "Para agendar a su hijo/a le atiende una persona de recepción en un momento.";
    async Task AssertHandedToReception(string sent)
    {
        Assert.StartsWith(ToReception, sent);
        Assert.Equal("PERSONA", Options()[0].Id);
        Assert.Contains(await h.Db.Activities.ToListAsync(), a => a.Kind == "handoff_offer" && a.Body.Contains("agenda de dependientes por WhatsApp apagada"));
        Assert.Empty(await h.Pending("proposal"));
        Assert.Empty(await h.Pending("intake"));
        Assert.Empty(Writes);
    }

    [Fact]
    public void TheSwitchIsOffByDefault() => Assert.False(Attention.Recommended.Dependents);

    [Fact]
    public async Task SwitchOff_AskingForAChildGoesToReceptionAtOnce()
    {
        await LinkChild(); await Switch(false);
        await AssertHandedToReception(await Tap("Quiero una cita para mi hijo el jueves")); // NoModel: the model is not consulted
    }

    [Fact]
    public async Task SwitchOff_AnHourTappedForAChildGoesToReception()
    {
        await LinkChild(); await Switch(false);
        await h.Say("patient", "Quiero una cita para mi hijo");
        await AssertHandedToReception(await Tap(Slot));
    }

    [Fact]
    public async Task SwitchOff_AModelProposalForAChildGoesToReception()
    {
        await LinkChild(); await Switch(false);
        await h.Say("patient", "Quiero una cita para mi hijo");
        var model = h.Model(AgentHarness.ToolCall("propose_action", new { action = "create", doctorId = doctor.ToString(), startsAt = start.ToString("O"), durationMinutes = 30, forKey = "YO" }), AgentHarness.Reply("Listo"));
        await AssertHandedToReception(await Tap("el jueves a las 9", model));
    }

    [Fact]
    public async Task SwitchOff_AnotherHourAfterAskingForAChildGoesToReception()
    {
        await LinkChild(); await Switch(false);
        await h.Say("patient", "Quiero una cita para mi hijo");
        await AssertHandedToReception(await Tap("AGENDAR")); // «Otro horario» on a card is this same command
    }

    [Theory]
    [InlineData("PARA D1")]
    [InlineData("PARA NUEVO")]
    public async Task SwitchOff_AChildChosenFromAListIssuedBeforeGoesToReception(string tap)
    {
        await LinkChild();
        Assert.Equal("¿Para quién es la cita?", await Tap(Slot)); // asked while the switch was on
        await Switch(false);
        await AssertHandedToReception(await Tap(tap));
    }

    [Fact]
    public async Task SwitchOff_AnHourChosenForAChildBeforeGoesToReception()
    {
        await LinkChild();
        await Tap("AGENDAR"); await Tap("PARA D1");
        await Switch(false);
        await AssertHandedToReception(await Tap(Slot));
    }

    [Fact]
    public async Task SwitchOff_TheWriterIsBookedAsAlwaysAndTheirCardNamesThem()
    {
        await LinkChild(); await Switch(false);
        Assert.DoesNotContain("¿Para quién", await Tap("AGENDAR"));
        Assert.DoesNotContain(Options(), o => o.Id.StartsWith("PARA "));
        var card = await Tap(Slot);
        Assert.StartsWith("Cita para usted, *Marta*: ", card);
        Assert.DoesNotContain("Luis", card);
        Assert.DoesNotContain(child.ToString(), Assert.Single(await h.Pending("proposal")).Body);
        Assert.DoesNotContain("Luis", await Tap("MISCITAS")); // MEN-15 is behind the switch too
    }

    [Fact]
    public async Task SwitchOff_SayingItIsForTheWriterAfterAChildBooksTheWriter()
    {
        await LinkChild(); await Switch(false);
        await h.Say("patient", "Quiero una cita para mi hijo");
        await h.Say("patient", "no, mejor para mí");
        Assert.StartsWith("Cita para usted, *Marta*: ", await Tap(Slot));
    }

    // Revisión ronda final (Important): with the switch off, a child named in words the «para mi hijo» pattern did not catch got the writer's own
    // card, and CONFIRMAR booked the child on the writer's record. Any sign of a child in the session now hands over, linked or not, at every close.
    [Theory]
    [InlineData("Necesito una consulta para mi hijo", true)]
    [InlineData("Mi hijo necesita una cita", true)]
    [InlineData("Quiero una cita para Luis", true)]
    [InlineData("cita para mi hijito", true)]
    [InlineData("Necesito una consulta para mi hijo", false)]
    [InlineData("cita para mi hijito", false)]
    public async Task SwitchOff_AChildInOtherWordsGoesToReceptionWhenTheHourIsTapped(string asked, bool linked)
    {
        if (linked) await LinkChild();
        await Switch(false);
        await h.Say("patient", asked);
        await AssertHandedToReception(await Tap(Slot));
    }

    [Theory]
    [InlineData("Mi hijo necesita una cita")]
    [InlineData("Quiero una cita para Luis")]
    [InlineData("cita para mi hijito")]
    public async Task SwitchOff_AChildInOtherWordsGoesToReceptionWhenTheModelProposes(string asked)
    {
        await LinkChild(); await Switch(false);
        await h.Say("patient", asked);
        var model = h.Model(AgentHarness.ToolCall("propose_action", new { action = "create", doctorId = doctor.ToString(), startsAt = start.ToString("O"), durationMinutes = 30, forKey = "YO" }), AgentHarness.Reply("Listo"));
        await AssertHandedToReception(await Tap("el jueves a las 9", model));
    }
}
