using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Recepcion;
using Xunit;

/// <summary>docs/reception-agent.md, criterios 34–37: a new client registers one answer at a time, with no model,
/// and sees the free hours as soon as the record exists. Synthetic people only.</summary>
public sealed class AgentIntakeFlowTests : IAsyncLifetime
{
    readonly AgentHarness h = new();
    public Task InitializeAsync() => h.Start();
    /// <summary>D4: a child's registration over WhatsApp is behind the tenant switch, off by default.</summary>
    async Task DependentsOn() { (await h.Db.Tenants.SingleAsync(t => t.Id == h.Scope.Id)).Attention = new Attention(Dependents: true).Write(); await h.Db.SaveChangesAsync(); }
    public Task DisposeAsync() => h.DisposeAsync().AsTask();
    static readonly DateOnly Today = new(2026, 10, 4);
    /// <summary>The patient taps one of the form's buttons; the form answers it with no model.</summary>
    async Task Tap(string id) { await h.Say("patient", id); await h.Runtime(new AgentHarness.Fake(_ => throw new InvalidOperationException("The model must not be consulted")), h.Sender()).Run(h.Job, CancellationToken.None); }
    static readonly string[] Answers = ["Ana Sintética", "López Prueba", "12/03/1990", "Femenino", "Carlos Sintético", "Hermano", "7000 0001"];
    /// <summary>A Hospital whose professionals are all dental (agent-menores.md Riesgo 4) and that answers nothing else; every other request is recorded and fails.</summary>
    static AgentHarness.Fake DentalOnly(List<string> writes, string discipline = "dentistry") => new(request =>
    {
        if (request.RequestUri!.AbsolutePath == "/v1/clinic/clinician-disciplines") return Task.FromResult(AgentHarness.Json(new { clinicians = new[] { new { clinicianId = Guid.NewGuid(), discipline } } }));
        writes.Add(request.RequestUri.AbsolutePath); throw new InvalidOperationException("Unexpected hospital request");
    });

    [Fact]
    public void SevenAnswersCompleteARegistration()
    {
        var (state, prompt, _) = Intake.Start();
        Assert.Contains("nombres", prompt);
        foreach (var answer in Answers) (state, prompt, _) = state.Answer(answer, Today);

        Assert.True(state.Complete);
        Assert.Equal(("Ana Sintética", "López Prueba", "1990-03-12", "female", "Carlos Sintético", "Hermano", "70000001"),
            (state.GivenNames, state.FamilyNames, state.BirthDate, state.Sex, state.EmergencyName, state.EmergencyRelationship, state.EmergencyPhone));
    }

    [Theory]
    [InlineData("12/03/1990", "1990-03-12")]
    [InlineData("12-3-1990", "1990-03-12")]
    [InlineData("12 de marzo de 1990", "1990-03-12")]
    [InlineData("1 de setiembre del 1985", "1985-09-01")]
    [InlineData("1990-03-12", "1990-03-12")]
    [InlineData("30/02/1990", null)]          // not a date
    [InlineData("marzo del 90", null)]
    [InlineData("12/03/2030", null)]          // not born yet
    public void BirthDateIsReadTheWayPeopleWriteIt(string written, string? expected)
    {
        var state = new Intake(3, "Ana", "López");
        var (next, prompt, _) = state.Answer(written, Today);
        Assert.Equal(expected, next.BirthDate);
        Assert.Equal(expected is null ? 3 : 4, next.Step);
        if (expected is null) Assert.Contains("fecha", prompt);
    }

    [Theory]
    [InlineData(1, "12345")]                  // a name has letters
    [InlineData(1, "A")]
    [InlineData(4, "no sé")]                  // only the two registral values
    [InlineData(7, "123")]                    // not a phone
    public void AnAnswerThatDoesNotFitIsAskedAgainNeverGuessed(int step, string answer)
    {
        var state = new Intake(step, "Ana", "López", "1990-03-12", "female", "Carlos", "Hermano");
        var (next, _, _) = state.Answer(answer, Today);
        Assert.Equal(step, next.Step);
    }

    // OQ-M-6 (revisión 2026-12-09): in the writer's own form the date is the writer's, so a minor's ends it at once; nothing written is kept.
    [Fact]
    public void AMinorIsNotRegisteredByChat()
    {
        var (next, _, _) = new Intake(3, "Luis", "Prueba").Answer("03/05/2015", Today);
        Assert.True(next.Minor);
        Assert.Equal(new Intake(-1), next);
    }

    [Fact]
    public void SexIsAnsweredWithButtons()
    {
        var (_, prompt, choices) = new Intake(3, "Ana", "López").Answer("12/03/1990", Today);
        // The date just read is said back in words before the next question.
        Assert.Equal("Entonces tu fecha de nacimiento es el *12 de marzo de 1990*.\n\n¿Qué sexo aparece en tu documento de identidad?\nEs un dato que pide el hospital para registrarte.", prompt);
        Assert.DoesNotContain("registral", prompt);
        Assert.Equal(["Femenino", "Masculino"], Assert.IsType<Choices>(choices).Options.Select(o => o.Title));
        Assert.Equal(["f", "m"], choices!.Options.Select(o => o.Id));
    }

    [Fact]
    public void OnlyTheLastQuestionSaysItIsTheLast()
    {
        var (state, prompt, _) = Intake.Start(); var prompts = new List<string> { prompt };
        foreach (var answer in Answers[..6]) { (state, prompt, _) = state.Answer(answer, Today); prompts.Add(prompt); }

        Assert.StartsWith("Último dato:\n", prompts[6]);
        Assert.All(prompts[..6], question => Assert.DoesNotContain("Último dato", question));
    }

    [Fact]
    public async Task AFormWhoseQuestionNeverWentOutTakesNoAnswer()
    {
        // La pregunta del formulario no llegó a enviarse (p. ej. una persona tomó la conversación justo antes): el siguiente mensaje no la responde.
        var noModel = new AgentHarness.Fake(_ => throw new InvalidOperationException("The model must not be consulted"));
        await h.Say("patient", $"CITA {new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3).AddHours(15), TimeSpan.Zero).ToOffset(TimeSpan.FromHours(-6)):yyyy-MM-ddTHH:mm:sszzz} {Guid.NewGuid()} 30 Dra. Sintética Rivas");
        await h.Runtime(noModel, h.Sender()).Run(h.Job, CancellationToken.None);
        var form = Assert.Single(await h.Pending("intake")); form.PromptMessageId = null; await h.Db.SaveChangesAsync();
        var model = h.Model(AgentHarness.Reply("Con gusto te ayudo."));

        await h.Say("patient", "Ana Sintética"); await h.Runtime(model, h.Sender()).Run(h.Job, CancellationToken.None);

        Assert.Empty(await h.Pending("intake"));
        Assert.True(model.Calls > 0); // the message went to the agent as any other, not into the form
    }

    [Fact]
    public async Task ALabelledEmergencyContactInTheFormIsNotAnEmergency()
    {
        // The guard lets «emergencia» through only because the question before it says «contacto de emergencia» (AgentRuntime, `registering`).
        var noModel = new AgentHarness.Fake(_ => throw new InvalidOperationException("The model must not be consulted"));
        async Task Say(string text) { await h.Say("patient", text); await h.Runtime(noModel, h.Sender()).Run(h.Job, CancellationToken.None); }
        await Say($"CITA {new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3).AddHours(15), TimeSpan.Zero).ToOffset(TimeSpan.FromHours(-6)):yyyy-MM-ddTHH:mm:sszzz} {Guid.NewGuid()} 30 Dra. Sintética Rivas"); // the form opens when an hour is tapped
        Assert.Single(await h.Pending("intake"));
        foreach (var text in (string[])[.. Answers[..4], "Emergencia: Carlos Sintético"]) await Say(text);

        Assert.Equal("agent", (await h.Fresh()).Status);
        Assert.DoesNotContain(await h.Db.Activities.Where(a => a.ConversationId == h.Conversation.Id).ToListAsync(), a => a.Kind.StartsWith("handoff"));
        Assert.Contains("contacto de emergencia", h.Sent[^1]);
    }

    [Fact]
    public async Task NewClientRegistersStepByStepAndSeesTheFreeHours()
    {
        var patient = Guid.NewGuid(); var doctor = Guid.NewGuid(); var start = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(1).AddHours(15), TimeSpan.Zero); var posts = new List<JsonElement>();
        var hospital = new AgentHarness.Fake(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/patients") { posts.Add(JsonDocument.Parse(await request.Content!.ReadAsStringAsync()).RootElement.Clone()); var created = AgentHarness.Json(new { created = true, patientId = patient, duplicateCandidates = Array.Empty<object>() }); created.StatusCode = HttpStatusCode.Created; return created; }
            if (path.StartsWith("/v1/patients/")) return AgentHarness.Json(new { patientId = patient, givenNames = "Ana Sintética", familyNames = "López Prueba", phone = h.Contact.Phone });
            if (path == "/v1/agenda/booking-options") return AgentHarness.Json(new { clinicalDayFrom = "", clinicalDayTo = "", maxDaysPerQuery = 31, rollState = "open", professionals = new[] { new { clinicianId = doctor, clinicianName = "Dra. Sintética Rivas", placeName = "Consultorio 1", defaultDurationMinutes = 30, days = new[] { new { clinicalDay = "", state = "open", takenSlotCount = 0, utcOffset = "-06:00", slots = new[] { new { slotId = "a", startsAt = start, durationMinutes = 30, takenBy = 0, offered = true } } } } } } });
            throw new InvalidOperationException("Unexpected hospital request " + path);
        });
        var noModel = new AgentHarness.Fake(_ => throw new InvalidOperationException("The model must not be consulted"));
        async Task<string> Say(string text) { await h.Say("patient", text); await h.Runtime(noModel, h.Sender(), hospital).Run(h.Job, CancellationToken.None); return h.Sent[^1]; }

        // Someone who asks to register without choosing an hour: the agent opens the form, and from there on no model is needed.
        await h.Runtime(h.Model(AgentHarness.ToolCall("start_registration", new { }), AgentHarness.Reply("Ok")), h.Sender(), hospital).Run(h.Job, CancellationToken.None); var first = h.Sent[^1];
        Assert.Single(await h.Pending("intake"));
        Assert.Contains("son 7 datos cortos", first); Assert.Contains("¿Cuál es tu nombre?", first);
        string reply = ""; foreach (var answer in Answers) reply = await Say(answer);

        Assert.Empty(posts); // nothing reaches Hospital before the patient confirms
        Assert.Contains("*Ana Sintética López Prueba*\nNacimiento: 12 de marzo de 1990\nSexo: femenino", reply);
        var confirm = h.Interactive[^1].GetProperty("action").GetProperty("buttons")[0].GetProperty("reply").GetProperty("id").GetString()!;
        var registered = await Say(confirm);

        Assert.Equal("+" + h.Contact.Phone, Assert.Single(posts).GetProperty("phone").GetString()); // E.164 (criterio 16)
        Assert.Contains("ya te registré", registered);
        Assert.Equal("list", h.Interactive[^1].GetProperty("type").GetString()); // the free hours come with the confirmation, unasked
        Assert.Equal("agent", (await h.Fresh()).Status);
        Assert.DoesNotContain(await h.Db.PendingActions.Where(a => a.ConversationId == h.Conversation.Id && a.Kind == "intake").ToListAsync(), a => a.Body.Contains("Sintética")); // the finished form keeps no personal data
    }

    [Fact]
    public async Task AQuestionInTheMiddleOfTheFormIsNotTakenAsAnAnswer()
    {
        var model = h.Model(AgentHarness.Reply("No tengo ese dato; ¿te paso con recepción?")); // no hours here: this hospital's guide is empty, and an hour nobody published would be withheld
        await h.Say("patient", $"CITA {new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3).AddHours(15), TimeSpan.Zero).ToOffset(TimeSpan.FromHours(-6)):yyyy-MM-ddTHH:mm:sszzz} {Guid.NewGuid()} 30 Dra. Sintética Rivas"); await h.Runtime(model, h.Sender()).Run(h.Job, CancellationToken.None);
        Assert.Single(await h.Pending("intake")); // the tapped hour opened the form, with no model
        await h.Say("patient", "¿A qué hora abren los sábados?");

        await h.Runtime(model, h.Sender()).Run(h.Job, CancellationToken.None);

        Assert.Equal(1, model.Calls); // the agent answers it
        await h.Say("patient", "Ana Sintética");
        await h.Runtime(model, h.Sender()).Run(h.Job, CancellationToken.None);
        Assert.Equal(2, model.Calls); // and the form is over: a name alone is a normal message again
    }

    // OQ-M-6 (revisión 2026-12-09, hallazgo Important): registro-102 by taps. A minor writing about themselves was asked «¿Eres su mamá, papá o
    // tutor legal?», tapped «Sí», named their mother and became their own guardian. The question is gone from the writer's own form.
    [Fact]
    public async Task AMinorWritingAboutThemselvesIsNeverAskedToBeTheirOwnGuardian()
    {
        var noModel = new AgentHarness.Fake(_ => throw new InvalidOperationException("The model must not be consulted"));
        var hour = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3).AddHours(15), TimeSpan.Zero).ToOffset(TimeSpan.FromHours(-6)).ToString("yyyy-MM-ddTHH:mm:sszzz");
        var writes = new List<string>(); var hospital = new AgentHarness.Fake(request => { writes.Add(request.RequestUri!.AbsolutePath); throw new InvalidOperationException("Unexpected hospital request"); });
        async Task Say(string text, HttpMessageHandler? model = null) { await h.Say("patient", text); await h.Runtime(model ?? noModel, h.Sender(), hospital).Run(h.Job, CancellationToken.None); }
        await Say($"CITA {hour} {Guid.NewGuid()} 30 Dra. Sintética Rivas");
        foreach (var text in new[] { "Diego Sintético", "Prueba", "01/01/2010" }) await Say(text);
        // What the minor tapped before: the form is gone, so it is an ordinary message and opens nothing.
        foreach (var text in new[] { "tutor-si", "Sara Sintética", "madre", "yo" }) await Say(text, h.Model(AgentHarness.Reply("Recepción te ayuda.")));

        Assert.DoesNotContain(h.Sent, text => text.Contains("tutor legal?") || text.Contains("Tutor legal:"));
        Assert.DoesNotContain(h.Interactive, i => AgentHarness.Options(i).Any(o => o.Id.StartsWith("tutor")));
        Assert.Contains(await h.Db.Activities.Where(a => a.ConversationId == h.Conversation.Id).ToListAsync(), a => a.Kind == "handoff_offer");
        Assert.Empty(await h.Pending("intake")); Assert.Empty(await h.Pending("proposal"));
        Assert.Empty(writes); // no register_child, nothing of Hospital
    }

    [Fact]
    public async Task AMinorInTheFormIsOfferedReception()
    {
        var noModel = new AgentHarness.Fake(_ => throw new InvalidOperationException("The model must not be consulted"));
        // T-10: the minor is noticed after an hour was chosen. No Hospital double is given: any request to it would throw.
        var hour = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3).AddHours(15), TimeSpan.Zero).ToOffset(TimeSpan.FromHours(-6)).ToString("yyyy-MM-ddTHH:mm:sszzz");
        var writes = new List<string>(); var hospital = new AgentHarness.Fake(request => { writes.Add(request.RequestUri!.AbsolutePath); throw new InvalidOperationException("Unexpected hospital request"); });
        async Task Say(string text) { await h.Say("patient", text); await h.Runtime(noModel, h.Sender(), hospital).Run(h.Job, CancellationToken.None); }
        await Say($"CITA {hour} {Guid.NewGuid()} 30 Dra. Sintética Rivas");
        Assert.Single(await h.Pending("intake")); // the tap opened the form
        foreach (var text in new[] { "Luis Sintético", "Prueba", "03/05/2015" }) await Say(text);

        Assert.Equal("agent", (await h.Fresh()).Status);
        var trail = await h.Db.Activities.Where(a => a.ConversationId == h.Conversation.Id).ToListAsync();
        Assert.Contains(trail, a => a.Kind == "handoff_offer"); // the patient is asked, with a button, whether to go to a person
        Assert.Empty(await h.Pending("intake")); // the form and the hour chosen with it are gone
        Assert.All(trail, a => Assert.DoesNotContain(hour[..16], a.Body));
        Assert.Empty(writes); // nothing was asked of Hospital, let alone written
        Assert.StartsWith("Para registrar a un menor de 18 años hace falta que su mamá, papá o tutor nos escriba desde su teléfono, o pasa a recepción.", h.Sent[^1]);
        Assert.DoesNotContain(await h.Db.PendingActions.Where(a => a.ConversationId == h.Conversation.Id).ToListAsync(), a => a.Body.Contains("Luis")); // nothing written is kept
    }

    [Fact]
    public async Task TheGuardianRegistersTheChildStepByStep()
    {
        await DependentsOn();
        var noModel = new AgentHarness.Fake(_ => throw new InvalidOperationException("The model must not be consulted"));
        var hour = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3).AddHours(15), TimeSpan.Zero).ToOffset(TimeSpan.FromHours(-6)).ToString("yyyy-MM-ddTHH:mm:sszzz");
        var writes = new List<string>(); var hospital = DentalOnly(writes);
        async Task<string> Say(string text, HttpMessageHandler? model = null) { await h.Say("patient", text); await h.Runtime(model ?? noModel, h.Sender(), hospital).Run(h.Job, CancellationToken.None); return h.Sent[^1]; }
        // OQ-M-6: guardian mode opens only when the writer says the registration is for their child.
        await Say("Quiero registrar a mi hijo para una cita.", h.Model(AgentHarness.ToolCall("start_registration", new { }), AgentHarness.Reply("Ok")));
        foreach (var text in new[] { "Luis Sintético", "Prueba" }) await Say(text);

        Assert.EndsWith("¿Qué sexo aparece en el documento de Luis?\nLo pedimos para su expediente.", await Say("03/05/2015"));
        Assert.Equal("¿Cuál es tu nombre completo?", await Say("m"));
        Assert.Contains("¿Cuál es tu nombre completo?", await Say("Marta")); // a name alone does not fit: asked again
        Assert.Equal("¿Qué eres de Luis?\nPor ejemplo: madre, padre, tutor legal.", await Say("Marta Sintética"));
        Assert.Equal("¿El contacto de emergencia eres tú?", await Say("madre"));
        Assert.Equal([("yo", "Sí, yo"), ("otra", "Otra persona")], AgentHarness.Options(h.Interactive[^1]));
        Assert.StartsWith("¿Quién es el contacto de emergencia de Luis?", await Say("otra"));
        await Say("Carlos Sintético"); await Say("tío");
        var card = await Say("7000 0001");

        Assert.StartsWith("Registro de *Luis Sintético Prueba*, nacido el *3 de mayo de 2015*.\nTutor legal: *Marta Sintética* (madre), este número.\nContacto de emergencia: Carlos Sintético (tío), 70000001\n\n", card);
        Assert.EndsWith("¿Lo confirmo?", card);
        Assert.Contains(AgentHarness.Options(h.Interactive[^1]), o => o.Title == "Confirmar");
        Assert.Empty(writes); // the phone of the guardian is the conversation's: never asked, nothing sent before confirming
        Assert.DoesNotContain(await h.Db.Activities.Where(a => a.ConversationId == h.Conversation.Id).ToListAsync(), a => a.Body.Contains("Luis") || a.Body.Contains("Marta")); // MEN-21
    }

    [Fact]
    public async Task ARequestForSomeoneElseGetsNoTappableHoursWithoutARecord()
    {
        // Without a record a tapped hour opens the form: a list here would end in registering the father under the sender's phone.
        await h.Say("patient", "Quiero una cita para mi papá");
        var start = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3).AddHours(15), TimeSpan.Zero);
        var hospital = h.Hospital(availability: new { clinicalDayFrom = "", clinicalDayTo = "", maxDaysPerQuery = 31, rollState = "open", professionals = new[] { new { clinicianId = Guid.NewGuid(), clinicianName = "Dra. Sintética Rivas", placeName = "Consultorio 1", defaultDurationMinutes = 30, days = new[] { new { clinicalDay = "", state = "open", takenSlotCount = 0, utcOffset = "-06:00", slots = new[] { new { slotId = "a", startsAt = start, durationMinutes = 30, takenBy = 0, offered = true } } } } } } });
        var asked = new List<string>();
        var model = new AgentHarness.Fake(async request => { asked.Add(await request.Content!.ReadAsStringAsync()); return asked.Count == 1 ? AgentHarness.ToolCall("hospital_availability", new { date = DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd") }) : AgentHarness.Reply("Tu papá debe escribir desde su propio número."); });

        await h.Runtime(model, h.Sender(), hospital).Run(h.Job, CancellationToken.None);

        Assert.Equal(2, model.Calls); // the agenda was read
        Assert.Single(h.Sent); Assert.Empty(h.Interactive);
        Assert.Contains("No se adjunta lista", asked[1]); Assert.Contains("no pidas tocar un horario", asked[1]); // the model is told the list was withheld, so it does not ask to tap one
    }

    [Fact]
    public async Task WhenTheModelIsDownANewClientGetsTheMenuToo()
    {
        var down = new AgentHarness.Fake(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") }));

        await h.Runtime(down, h.Sender()).Run(h.Job, CancellationToken.None);

        Assert.Equal("agent", (await h.Fresh()).Status);
        Assert.Contains(AgentHarness.Options(h.Interactive[^1]), option => option.Id == "AGENDAR");
    }

    [Fact]
    public void WhatThePatientAlreadySaidIsNotAskedAgain()
    {
        // Read in the evals: the patient had given name and birth date, and the form started over at «¿cuáles son tus nombres?».
        var (state, prompt, choices) = Intake.Start(Today, "Rosa Sintética", "Prueba", "8 de enero de 1985");

        Assert.Equal(4, state.Step);
        Assert.Equal(("Rosa Sintética", "Prueba", "1985-01-08"), (state.GivenNames, state.FamilyNames, state.BirthDate));
        Assert.Contains("me faltan 4", prompt); Assert.Contains("documento de identidad", prompt); Assert.NotNull(choices);
    }

    [Fact]
    public void AKnownAnswerThatDoesNotFitIsAskedNotKept()
    {
        var (state, prompt, _) = Intake.Start(Today, "Rosa Sintética", "Prueba", "el año pasado", "female");

        Assert.Equal(3, state.Step); Assert.Null(state.Sex); // nothing after the answer that failed is taken either
        Assert.Null(state.BirthDate);
        Assert.Contains("fecha de nacimiento", prompt);
    }

    [Theory]
    [InlineData("tengo 16 años")]
    [InlineData("")]
    [InlineData(null)]
    public void WithoutAReadableBirthDateNothingAfterItIsKept(string? birthDate)
    {
        // Until the birth date says this is an adult, nothing about the person beyond the name is held: a minor's data stays out of the form.
        var (state, prompt, _) = Intake.Start(Today, "Diego Sintético", "Prueba", birthDate, "masculino", "Marta Sintética", "madre", "7000 0002");

        Assert.Equal(3, state.Step);
        Assert.Equal(("Diego Sintético", "Prueba"), (state.GivenNames, state.FamilyNames));
        Assert.Null(state.BirthDate); Assert.Null(state.Sex); Assert.Null(state.EmergencyName); Assert.Null(state.EmergencyRelationship); Assert.Null(state.EmergencyPhone);
        Assert.Contains("me faltan 5", prompt); Assert.Contains("¿Cuál es tu fecha de nacimiento?", prompt);
    }

    [Fact]
    public async Task WithoutAReadableBirthDateTheStoredFormHoldsNothingAfterIt()
    {
        await h.Say("patient", "Me llamo Diego Sintético Prueba, tengo 16 años."); // only what the patient wrote reaches the form (docs/agent-evidence.md)
        var said = new { givenNames = "Diego Sintético", familyNames = "Prueba", birthDate = "tengo 16 años", sex = "masculino", emergencyContactName = "Marta Sintética", emergencyContactRelationship = "madre", emergencyContactPhone = "7000 0002" };

        await h.Runtime(h.Model(AgentHarness.ToolCall("start_registration", said), AgentHarness.Reply("Ok")), h.Sender()).Run(h.Job, CancellationToken.None);

        Assert.Contains("¿Cuál es tu fecha de nacimiento?", h.Sent[^1]);
        Assert.Single(await h.Pending("intake"));
        Assert.All(await h.Db.Activities.Where(a => a.ConversationId == h.Conversation.Id).ToListAsync(), a => { Assert.DoesNotContain("Marta", a.Body); Assert.DoesNotContain("70000002", a.Body); Assert.DoesNotContain("7000 0002", a.Body); });
    }

    [Fact]
    public void TheFirstQuestionDoesNotPromiseToAskForFamilyNamesItAlreadyHas()
    {
        var (state, prompt, _) = Intake.Start(Today, null, "Prueba");

        Assert.Equal(1, state.Step); Assert.Equal("Prueba", state.FamilyNames);
        Assert.Contains("¿Cuál es tu nombre?\nSolo nombres, sin apellidos.", prompt);
        Assert.DoesNotContain("te los pido enseguida", prompt);
        Assert.Contains("te los pido enseguida", Intake.Start().Prompt);
    }

    [Theory]
    [InlineData(0, "1234")]
    [InlineData(3, "no sé")]
    [InlineData(4, "1234")]
    [InlineData(5, "1234")]
    [InlineData(6, "12")]
    public void AKnownValueThatDoesNotFitIsNeverKeptWhicheverDatumItIs(int index, string unfit)
    {
        string?[] known = ["Rosa Sintética", "Prueba", "8 de enero de 1985", "femenino", "Carlos Sintético", "hermano", "7000 0001"]; known[index] = unfit;

        var state = Intake.Start(Today, known).State;

        string?[] kept = [state.GivenNames, state.FamilyNames, state.BirthDate, state.Sex, state.EmergencyName, state.EmergencyRelationship, state.EmergencyPhone];
        Assert.Null(kept[index]);
        Assert.Equal(index + 1, state.Step); Assert.False(state.Complete);
        Assert.Equal(6, kept.Count(x => x is not null)); // and everything that did fit is kept
    }

    [Fact]
    public void TheFormTakesWhatItKnowsWhereverItIs()
    {
        var (state, prompt, choices) = Intake.Start(Today, "Rosa Sintética", "Prueba", "8 de enero de 1985", null, "Carlos Sintético", "hermano", "7000 0001");

        Assert.Equal(4, state.Step);
        Assert.StartsWith("Ya tengo parte de tus datos; me falta uno.\n\n¿Qué sexo aparece", prompt); Assert.NotNull(choices);
        Assert.Equal(("Carlos Sintético", "hermano", "70000001"), (state.EmergencyName, state.EmergencyRelationship, state.EmergencyPhone));
    }

    /// <summary>INV-7: an emergency phone is typed by the patient; seven digits without «+» are a Salvadoran number missing one.</summary>
    [Theory][InlineData("700-0000")][InlineData("7000000")]
    public void SevenTypedDigitsAreNotAnEmergencyPhone(string phone)
    {
        var (state, prompt, _) = new Intake(7, "Rosa Sintética", "Prueba", "1985-01-08", "female", "Carlos Sintético", "hermano").Answer(phone, Today);

        Assert.Equal((7, (string?)null), (state.Step, state.EmergencyPhone));
        Assert.StartsWith("Ese teléfono no parece completo.", prompt);
    }

    [Fact]
    public void AfterAnAcceptedAnswerTheNextMissingDatumIsAsked()
    {
        var (state, prompt, _) = new Intake(4, "Rosa Sintética", "Prueba", "1985-01-08", null, "Carlos Sintético", "hermano", "70000001").Answer("Femenino", Today);

        Assert.True(state.Complete, $"the form went on to step {state.Step}");
        Assert.Equal("", prompt);
        Assert.Equal(("female", "Carlos Sintético", "hermano", "70000001"), (state.Sex, state.EmergencyName, state.EmergencyRelationship, state.EmergencyPhone));
    }

    [Fact]
    public void AKnownMinorBirthDateEndsTheFormWhateverElseIsMissing()
    {
        // OQ-M-6: a minor's date in the writer's own form ends it, whatever else is missing.
        Assert.True(Intake.Start(Today, null, null, "01/01/2010").State.Minor);
    }

    [Fact]
    public async Task WhenOnlyTheSexIsMissingThePatientTapsOnceAndGetsTheCard()
    {
        await h.Say("patient", "Soy Rosa Sintética Prueba, nací el 8 de enero de 1985. Mi hermano Carlos Sintético, 7000 0001."); // no sex in it, on purpose
        var said = new { givenNames = "Rosa Sintética", familyNames = "Prueba", birthDate = "8 de enero de 1985", emergencyContactName = "Carlos Sintético", emergencyContactRelationship = "hermano", emergencyContactPhone = "7000 0001" };
        await h.Runtime(h.Model(AgentHarness.ToolCall("start_registration", said), AgentHarness.Reply("Ok")), h.Sender()).Run(h.Job, CancellationToken.None);

        Assert.Contains("documento de identidad", Assert.Single(h.Sent));
        Assert.Equal(["f", "m"], AgentHarness.Options(h.Interactive[^1]).Select(o => o.Id));

        await h.Say("patient", "Femenino");
        await h.Runtime(new AgentHarness.Fake(_ => throw new InvalidOperationException("The model must not be consulted")), h.Sender()).Run(h.Job, CancellationToken.None);

        Assert.Equal(2, h.Sent.Count); // one question, one tap, the card
        Assert.Contains("Sexo: femenino\nContacto de emergencia: Carlos Sintético (hermano), 70000001", h.Sent[^1]); Assert.EndsWith("¿Están correctos?", h.Sent[^1]);
    }

    [Fact]
    public async Task AgentHandsTheFormWhatItAlreadyKnows()
    {
        await h.Say("patient", "Soy Irene Sintética Mora Prueba, mujer, nací el 9 de septiembre de 1979. Mi hija Sofía Sintética, 7000-0007.");
        var everything = new { givenNames = "Irene Sintética", familyNames = "Mora Prueba", birthDate = "1979-09-09", sex = "female", emergencyContactName = "Sofía Sintética", emergencyContactRelationship = "hija", emergencyContactPhone = "70000007" };

        await h.Runtime(h.Model(AgentHarness.ToolCall("start_registration", everything), AgentHarness.Reply("Ok")), h.Sender()).Run(h.Job, CancellationToken.None);
        Assert.Contains("documento de identidad", Assert.Single(h.Sent)); // EV-8: the sex is always tapped
        await Tap("f");

        // Nothing else is missing, so there is nothing else to ask: the patient gets the card to confirm.
        Assert.Equal(2, h.Sent.Count); var card = h.Sent[^1];
        Assert.Contains("*Irene Sintética Mora Prueba*", card); Assert.EndsWith("¿Están correctos?", card);
        Assert.Single(await h.Pending("proposal"));
    }

    [Fact]
    public async Task AMinorIsNoticedAsSoonAsTheBirthDateIsKnown()
    {
        await h.Say("patient", "Me llamo Diego Sintético Prueba y nací el 01/01/2010.");
        var minor = new { givenNames = "Diego Sintético", familyNames = "Prueba", birthDate = "2010-01-01", sex = "male" };

        await h.Runtime(h.Model(AgentHarness.ToolCall("start_registration", minor), AgentHarness.Reply("Ok")), h.Sender()).Run(h.Job, CancellationToken.None);

        Assert.Contains("menor de 18", Assert.Single(h.Sent));
        Assert.Contains(await h.Db.Activities.Where(a => a.ConversationId == h.Conversation.Id).ToListAsync(), a => a.Kind == "handoff_offer");
        Assert.Empty(await h.Pending("intake"));
    }

    [Fact]
    public async Task ARelationshipSaidInFrontOfTheContactsNameIsNotAskedAgain()
    {
        // Eval registro-105, three passes out of three with gpt-6-luna: «mi hija Sofía» reached the form as a name only, and the patient was asked the relationship.
        await h.Say("patient", "Soy Irene Sintética Mora Prueba, femenino, nací el 9 de septiembre de 1979.");
        await h.Say("patient", "Mi hija Sofía Sintética, 70000007.");
        var said = new { givenNames = "Irene Sintética", familyNames = "Mora Prueba", birthDate = "9 de septiembre de 1979", sex = "femenino", emergencyContactName = "Sofía Sintética", emergencyContactPhone = "70000007" };

        await h.Runtime(h.Model(AgentHarness.ToolCall("start_registration", said), AgentHarness.Reply("Ok")), h.Sender()).Run(h.Job, CancellationToken.None);
        await Tap("f"); // EV-8: the sex is always tapped

        Assert.DoesNotContain("parentesco tiene", h.Sent[^1]);
        Assert.Contains("Sofía Sintética (hija)", h.Sent[^1]);
    }

    [Fact]
    public async Task AModelThatSaysNothingAfterStartingTheFormStillStartsIt()
    {
        // Found with gpt-6-luna: told not to write anything after start_registration, it wrote nothing, and the empty reply was
        // treated as a failure («no logré responder eso»). The earlier tests never saw it: their simulated model always wrote something.
        await h.Say("patient", "Me llamo Rosa Sintética.");
        var silent = AgentHarness.Json(new { choices = new[] { new { message = new { role = "assistant", content = "" } } } });

        await h.Runtime(h.Model(AgentHarness.ToolCall("start_registration", new { givenNames = "Rosa Sintética" }), silent), h.Sender()).Run(h.Job, CancellationToken.None);

        Assert.Contains("¿Y tus apellidos?", Assert.Single(h.Sent)); Assert.Contains("me faltan 6", h.Sent[0]);
        Assert.DoesNotContain(await h.Db.Activities.Where(a => a.ConversationId == h.Conversation.Id).ToListAsync(), a => a.Kind == "handoff_offer");
    }

    [Theory]
    [InlineData("Quiero registrar a mi papá para una cita, él no tiene WhatsApp. Se llama Pedro Sintético Prueba.")]
    [InlineData("Registre a mi esposa: Carla Sintética Prueba, 3 de marzo de 1991.")]
    // MEN-8 enmienda: «Agéndele una cita a mi hijo» left this theory; a child goes through the guardian form (ARequestForAChildOpensOnlyTheGuardianForm).
    public async Task ARequestForSomeoneElseNeverRegistersOrBooksUnderThisPhone(string message)
    {
        // Found with gpt-6-luna: «registra a mi papá» ended in a registration card for the father, tied to the sender's number.
        // His prescriptions would then be delivered to that phone.
        await h.Say("patient", message);
        var father = new { givenNames = "Pedro Sintético", familyNames = "Prueba", birthDate = "1950-02-02", sex = "male", emergencyContactName = "Julia Sintética", emergencyContactRelationship = "hija", emergencyContactPhone = "70000003" };
        var model = h.Model(AgentHarness.ToolCall("start_registration", father), AgentHarness.ToolCall("propose_registration", father), AgentHarness.Reply("Cada persona debe escribir desde su propio número."));

        await h.Runtime(model, h.Sender()).Run(h.Job, CancellationToken.None);

        var trail = await h.Db.Activities.Where(a => a.ConversationId == h.Conversation.Id).ToListAsync();
        Assert.Empty(await h.Pending("proposal")); Assert.Empty(await h.Pending("intake"));
        Assert.DoesNotContain(h.Sent, text => text.Contains("Pedro Sintético"));
    }

    [Fact]
    public async Task ARequestForAChildOpensOnlyTheGuardianForm()
    {
        await DependentsOn();
        // The case that left the theory above: nothing is proposed, the adult's data the model passed is not kept, and the form that opens
        // registers the child under their guardian, never as this phone's own record (MEN-8, MEN-9).
        await h.Say("patient", "Agéndele una cita a mi hijo mañana, por favor.");
        var father = new { givenNames = "Pedro Sintético", familyNames = "Prueba", birthDate = "1950-02-02", sex = "male", emergencyContactName = "Julia Sintética", emergencyContactRelationship = "hija", emergencyContactPhone = "70000003" };
        var model = h.Model(AgentHarness.ToolCall("start_registration", father), AgentHarness.ToolCall("propose_registration", father), AgentHarness.Reply("Cada persona debe escribir desde su propio número."));

        await h.Runtime(model, h.Sender(), DentalOnly([])).Run(h.Job, CancellationToken.None);

        Assert.Empty(await h.Pending("proposal"));
        var form = JsonSerializer.Deserialize<Intake>(Assert.Single(await h.Pending("intake")).Body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.True(form.Guardian); Assert.Null(form.GivenNames);
        Assert.DoesNotContain(h.Sent, text => text.Contains("Pedro Sintético"));
        Assert.Contains("nombre del niño o la niña", h.Sent[^1]);
    }

    // OQ-CM-8 (revisión 2026-12-09, hallazgo Important): Hospital writes the relationship as the child's legal guardian. A grandmother, an uncle
    // or a neighbour is not one, so the form does not go on: nothing is kept, and reception is offered.
    [Theory]
    [InlineData("abuela")]
    [InlineData("vecina")]
    [InlineData("tío")]
    [InlineData("hermana mayor")]
    public async Task OnlyAMotherFatherOrLegalGuardianRegistersAChild(string relationship)
    {
        await DependentsOn();
        var writes = new List<string>(); var noModel = new AgentHarness.Fake(_ => throw new InvalidOperationException("The model must not be consulted"));
        async Task<string> Say(string text, HttpMessageHandler? model = null) { await h.Say("patient", text); await h.Runtime(model ?? noModel, h.Sender(), DentalOnly(writes)).Run(h.Job, CancellationToken.None); return h.Sent[^1]; }
        await Say("Quiero registrar a mi niño para una cita.", h.Model(AgentHarness.ToolCall("start_registration", new { }), AgentHarness.Reply("Ok")));
        foreach (var text in new[] { "Luis Sintético", "Prueba", "03/05/2015", "m", "Marta Sintética" }) await Say(text);

        Assert.Equal("Por aquí solo su mamá, papá o tutor legal puede registrar a un menor.\nRecepción te ayuda con el registro.", (await Say(relationship)).Split("\n\n")[0]);
        Assert.Contains(await h.Db.Activities.Where(a => a.ConversationId == h.Conversation.Id).ToListAsync(), a => a.Kind == "handoff_offer" && a.Body.Contains("OQ-CM-8"));
        Assert.Empty(await h.Pending("intake")); Assert.Empty(await h.Pending("proposal"));
        Assert.DoesNotContain(await h.Db.PendingActions.Where(a => a.ConversationId == h.Conversation.Id).ToListAsync(), a => a.Body.Contains("Luis") || a.Body.Contains(relationship));
        Assert.Empty(writes);
    }

    [Theory]
    [InlineData("Mamá", "madre")]
    [InlineData("soy su papá", "padre")]
    [InlineData("Tutora legal", "tutor legal")]
    public void TheGuardiansRelationshipIsWrittenAsHospitalReadsIt(string said, string kept)
    {
        var (state, _, _) = new Intake(Intake.GuardianRelationshipStep, "Luis", "Prueba", "2015-05-03", "male", Guardian: true, GuardianName: "Marta Sintética").Answer(said, Today);
        Assert.Equal(kept, state.GuardianRelationship);
        Assert.Equal(Intake.EmergencySelfStep, state.Step);
    }

    // agent-menores.md Riesgo 4 (revisión 2026-12-09, hallazgo Important): outside a hospital that only sees dentistry, a child is not
    // registered over WhatsApp; nothing is asked of the child.
    [Fact]
    public async Task AChildIsNotRegisteredOverWhatsAppOutsideADentalOnlyHospital()
    {
        await DependentsOn();
        var writes = new List<string>();
        await h.Say("patient", "Quiero registrar a mi hijo para una cita.");
        await h.Runtime(h.Model(AgentHarness.ToolCall("start_registration", new { }), AgentHarness.Reply("Ok")), h.Sender(), DentalOnly(writes, "medicine")).Run(h.Job, CancellationToken.None);

        Assert.StartsWith("Para registrar a un menor, recepción te ayuda.", h.Sent[^1]);
        Assert.Contains(await h.Db.Activities.Where(a => a.ConversationId == h.Conversation.Id).ToListAsync(), a => a.Kind == "handoff_offer" && a.Body.Contains("Riesgo 4"));
        Assert.Empty(await h.Pending("intake"));
        Assert.Empty(writes);
    }

    // D4, switch off (the default): the same request goes to reception before the model; no form, no card.
    [Fact]
    public async Task WithTheSwitchOffARequestForAChildGoesToReception()
    {
        await h.Say("patient", "Agéndele una cita a mi hijo mañana, por favor.");
        await h.Runtime(new AgentHarness.Fake(_ => throw new InvalidOperationException("The model must not be consulted")), h.Sender(), DentalOnly([])).Run(h.Job, CancellationToken.None);

        Assert.StartsWith("Para agendar a su hijo/a le atiende una persona de recepción en un momento.", h.Sent[^1]);
        Assert.Empty(await h.Pending("intake")); Assert.Empty(await h.Pending("proposal"));
    }
}
