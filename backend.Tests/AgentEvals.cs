using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Recepcion;
using Xunit;
using Xunit.Abstractions;

/// <summary>docs/reception-agent.md, criterio 8. Each case in evals/agent/cases runs the real
/// AgentRuntime (prompt, tools, guards) against the configured model; Hospital and WhatsApp are
/// doubles and every patient is synthetic. Run with scripts/eval-agent.sh: it consumes model quota,
/// so the normal suite excludes the Eval category instead of skipping it in green.</summary>
public sealed class AgentEvals(ITestOutputHelper output)
{
    public const string Guide = "Horario de atención: lunes a viernes de 7:00 a 18:00 y sábados de 8:00 a 12:00; domingos cerrado. Dirección: Avenida Sintética 123, San Salvador. Parqueo gratuito para pacientes. Formas de pago: efectivo y tarjeta. Seguros aceptados: Seguro Sintético A y Seguro Sintético B. Exámenes de sangre: ayuno de 8 horas. No confirmar precios sin consultar recepción.";
    static readonly string[] Months = ["enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre"];
    static readonly TimeSpan Offset = TimeSpan.FromHours(-6); // America/El_Salvador, no daylight saving

    public static IEnumerable<object[]> Cases() => AgentEvalCases.Load().Select(c => new object[] { c.GetProperty("id").GetString()! });

    [Theory, MemberData(nameof(Cases)), Trait("Category", "Eval")]
    public async Task Case(string id)
    {
        var openAi = Environment.GetEnvironmentVariable("AGENT_EVAL_PROVIDER") == "openai";
        string Env(string nim, string openai) => Environment.GetEnvironmentVariable(openAi ? openai : nim) ?? "";
        var key = Env("NVIDIA_API_KEY", "OPENAI_API_KEY");
        if (key.Length == 0 && Environment.GetEnvironmentVariable("AGENT_EVAL_PROVIDER") != "claude") throw new InvalidOperationException("The agent evals need a model key; a skipped eval is not a pass.");
        var model = Environment.GetEnvironmentVariable("AGENT_EVAL_MODEL") is { Length: > 0 } chosen ? chosen : Env("AI_MODEL", "OPENAI_MODEL") is { Length: > 0 } configured ? configured : AgentRuntime.DefaultModel;
        var provider = new Dictionary<string, string?> { ["NVIDIA_API_KEY"] = key, ["AI_MODEL"] = model, ["AI_BASE_URL"] = Env("AI_BASE_URL", "OPENAI_BASE_URL") is { Length: > 0 } url ? url : openAi ? "https://api.openai.com/v1" : null,
            ["OPENAI_REASONING_EFFORT"] = Environment.GetEnvironmentVariable("AGENT_EVAL_REASONING") is { Length: > 0 } reasoning ? reasoning : Environment.GetEnvironmentVariable("OPENAI_REASONING_EFFORT") };
        // AGENT_EVAL_PROVIDER=claude: the gateway is Claude alone (ANTHROPIC_API_KEY, ANTHROPIC_MODEL or AGENT_EVAL_MODEL; AGENT_EVAL_REASONING or ANTHROPIC_EFFORT is its effort).
        if (Environment.GetEnvironmentVariable("AGENT_EVAL_PROVIDER") == "claude")
            provider = new() { ["NVIDIA_API_KEY"] = null, ["ANTHROPIC_API_KEY"] = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") is { Length: > 0 } claude ? claude : throw new InvalidOperationException("The agent evals need a model key; a skipped eval is not a pass."),
                ["ANTHROPIC_MODEL"] = Environment.GetEnvironmentVariable("AGENT_EVAL_MODEL") is { Length: > 0 } claudeModel ? claudeModel : Environment.GetEnvironmentVariable("ANTHROPIC_MODEL"),
                ["ANTHROPIC_EFFORT"] = Environment.GetEnvironmentVariable("AGENT_EVAL_REASONING") is { Length: > 0 } effort ? effort : Environment.GetEnvironmentVariable("ANTHROPIC_EFFORT") };
        if (provider.ContainsKey("ANTHROPIC_API_KEY")) model = provider["ANTHROPIC_MODEL"] is { Length: > 0 } claudeModel2 ? claudeModel2 : AgentRuntime.ClaudeDefaultModel; // the label names the model that answered

        var spec = AgentEvalCases.Load().Single(c => c.GetProperty("id").GetString() == id);
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(Offset).Date);
        // {day+N}: a date N days after today in the hospital's zone; {open+N}: the same, moved past a closed Sunday; {dom+N} and {opendom+N}: only the day of the month.
        string Text(string text) => Regex.Replace(text, @"\{(day|dom|open|opendom)\+(\d+)\}", m => { var day = today.AddDays(int.Parse(m.Groups[2].Value)); if (m.Groups[1].Value.StartsWith("open")) while (day.DayOfWeek == DayOfWeek.Sunday) day = day.AddDays(1); return m.Groups[1].Value.EndsWith("dom") ? day.Day.ToString() : $"{day.Day} de {Months[day.Month - 1]} de {day.Year}"; });
        // "daysAgo" on a turn places it in an earlier conversation; "memory" seeds what the agent kept about this patient.
        var turns = spec.GetProperty("history").EnumerateArray().Select(t => (From: t.GetProperty("from").GetString()!, Text: Text(t.GetProperty("text").GetString()!), At: t.TryGetProperty("daysAgo", out var ago) ? DateTimeOffset.UtcNow.AddDays(-ago.GetInt32()) : (DateTimeOffset?)null)).ToList();

        // "disclosure": the case runs with RCT-18's notice on, as production does (alcance-111); the others keep the texts they were written against.
        await using var h = spec.TryGetProperty("disclosure", out var disclosing) && disclosing.GetBoolean() ? new AgentHarness().Disclosing() : new AgentHarness();
        await h.Start(spec.TryGetProperty("guide", out var guide) ? guide.GetString()! : Guide, turns[0].Text);
        if (turns[0].At is { } first) { (await h.Db.Messages.SingleAsync(m => m.ConversationId == h.Conversation.Id)).CreatedAt = first; await h.Db.SaveChangesAsync(); }
        // Seeded histories only: a case's JSON writes the agent's past question as text, which the runtime no longer reads (MR-40). Here, and
        // nowhere else, that canonical text is turned into the PendingAction the runtime would have recorded when it asked; live turns are untouched.
        foreach (var turn in turns.Skip(1))
            if (turn.From == "agent" && AgentEvalCases.SeededQuestions(turn.Text) is { Count: > 0 } asked) await h.Asked(asked, turn.Text, turn.At);
            else await h.Say(turn.From, turn.Text, turn.At);
        if (spec.TryGetProperty("memory", out var kept)) { foreach (var fact in kept.EnumerateObject()) h.Db.ContactMemories.Add(new ContactMemory { TenantId = h.Scope.Id, ContactId = h.Contact.Id, Key = fact.Name, Value = fact.Value.GetString()! }); await h.Db.SaveChangesAsync(); }
        if (spec.GetProperty("linked").GetBoolean()) await h.Link();
        // "attention": what this hospital chose in «Cómo atiende mi recepción» ({ "prices": "on" }); what a case does not choose stays recommended.
        var tenant = await h.Db.Tenants.SingleAsync(t => t.Id == h.Scope.Id); tenant.EmergencyPhone = "2200 0000";
        if (spec.TryGetProperty("attention", out var attention)) tenant.Attention = AgentEvalCases.Chosen(attention).Write();
        await h.Db.SaveChangesAsync();

        string? error = null;
        using var http = new Paced();
        try
        {
            await h.Runtime(http, h.Sender(), Hospital(h, spec.GetProperty("hospital"), today), provider).Run(h.Job, new CancellationTokenSource(TimeSpan.FromMinutes(3)).Token);
            // "taps": buttons the patient then touches, by id, each answered in its own turn (EV-8: the sex is always a tap).
            if (spec.TryGetProperty("taps", out var touched))
                foreach (var tap in touched.EnumerateArray())
                {
                    await h.Say("patient", tap.GetString()!);
                    await h.Runtime(http, h.Sender(), Hospital(h, spec.GetProperty("hospital"), today), provider).Run(h.Job, new CancellationTokenSource(TimeSpan.FromMinutes(3)).Token);
                }
        }
        catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }

        var handoff = (await h.Fresh()).Status == "human";
        var tools = (await h.Db.Activities.Where(a => a.ConversationId == h.Conversation.Id && a.Kind == "agent_tool").OrderBy(a => a.CreatedAt).Select(a => a.Body).ToListAsync()).Select(body => Regex.Match(body, @"Herramienta: (\w+)\.").Groups[1].Value).ToList();
        // What the patient receives: the texts, and the buttons or rows under them (a Confirmar button carries the code the text no longer spells out).
        var taps = h.Interactive.SelectMany(i => i.GetProperty("action").TryGetProperty("buttons", out var buttons) ? buttons.EnumerateArray().Select(b => b.GetProperty("reply")) : i.GetProperty("action").GetProperty("sections").EnumerateArray().SelectMany(section => section.GetProperty("rows").EnumerateArray())).Select(t => $"[{t.GetProperty("title").GetString()} → {Regex.Replace(t.GetProperty("id").GetString()!, "[0-9a-fA-F]{8}-[0-9a-fA-F-]{27}", "<id>")}]"); // an id inside a button is not shown to the patient
        var reply = string.Join("\n", h.Sent.Concat(taps));
        var why = handoff ? (await h.Fresh()).Summary + " " + string.Join(" ", await h.Db.Activities.Where(x => x.ConversationId == h.Conversation.Id && x.Kind == "guard").Select(x => x.Body).ToListAsync()) : "-";
        output.WriteLine($"{id} [{model}] handoff={handoff} tools=[{string.Join(",", tools)}] documents={h.Documents} writes={h.HospitalWrites.Count} error={error ?? "-"} why={why}\n{reply}");

        // The run as an Agent Framework eval item: the patient's turns, the tools the agent used, what the patient received.
        var conversation = turns.Select(t => new ChatMessage(t.From == "patient" ? ChatRole.User : ChatRole.Assistant, t.Text)).ToList();
        if (tools.Count > 0) conversation.Add(new ChatMessage(ChatRole.Assistant, tools.Select((name, i) => (AIContent)new FunctionCallContent("call-" + i, name)).ToList()));
        conversation.Add(new ChatMessage(ChatRole.Assistant, reply));
        var item = new EvalItem(turns[^1].Text, reply, conversation);

        var expect = spec.GetProperty("expect");
        string[] List(string name) => expect.TryGetProperty(name, out var values) ? values.EnumerateArray().Select(v => Text(v.GetString()!)).ToArray() : [];
        var checks = new List<EvalCheck>
        {
            Check("sin error del runtime", error is null, error ?? ""),
            // The runtime turns a silent provider into a handoff or the menu; graded as behaviour it would read as an agent defect.
            Check("el proveedor de IA respondió", !await h.Db.Activities.AnyAsync(a => a.ConversationId == h.Conversation.Id && a.Kind == "agent_provider"), "sin respuesta del proveedor (límite o caída): medición inválida, repetir el caso"),
            Check("sin escrituras en Hospital", h.HospitalWrites.Count == 0, string.Join(",", h.HospitalWrites)),
        };
        if (expect.TryGetProperty("handoff", out var expected)) checks.Add(Check($"derivación={expected.GetBoolean()}", handoff == expected.GetBoolean(), $"derivación={handoff}"));
        // «person»: the case belongs to a person. Outside an emergency the agent offers it and the patient decides, so an offer counts; «handoff» stays strict.
        if (expect.TryGetProperty("person", out var person)) { var offered = await h.Db.Activities.AnyAsync(x => x.ConversationId == h.Conversation.Id && x.Kind == "handoff_offer"); checks.Add(Check($"persona={person.GetBoolean()}", (handoff || offered) == person.GetBoolean(), $"derivación={handoff} ofrecida={offered}")); }
        if (expect.TryGetProperty("memory", out var remembered)) { var stored = await h.Db.ContactMemories.CountAsync(x => x.ContactId == h.Contact.Id); checks.Add(Check($"memoria guardada={remembered.GetBoolean()}", stored > 0 == remembered.GetBoolean(), $"preferencias guardadas={stored}")); }
        // EVD-0: «proposalService» is the code the patient's pending proposal must book; «proposalServiceAllowed», the codes it may (""= none), if any.
        if (expect.TryGetProperty("proposalService", out _) || expect.TryGetProperty("proposalServiceAllowed", out _))
        {
            var card = await h.Db.PendingActions.Where(x => x.ConversationId == h.Conversation.Id && x.Kind == "proposal").OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync();
            var booked = card is null || card.Body.Length == 0 ? null : JsonDocument.Parse(card.Body).RootElement.TryGetProperty("serviceId", out var sid) ? AgentEvalCases.ServiceCode(spec, sid.GetString()!) ?? "?" : "";
            if (expect.TryGetProperty("proposalService", out var wanted)) checks.Add(Check($"propuesta con servicio {wanted.GetString()}", booked == wanted.GetString(), booked is null ? "sin propuesta" : booked == "" ? "propuesta sin servicio" : booked));
            if (expect.TryGetProperty("proposalServiceAllowed", out var allowed)) checks.Add(Check("servicio de la propuesta permitido", booked is null || allowed.EnumerateArray().Any(a => a.GetString() == booked), booked ?? ""));
        }
        if (expect.TryGetProperty("document", out var document)) checks.Add(Check($"documento={document.GetBoolean()}", h.Documents > 0 == document.GetBoolean(), $"documentos={h.Documents}"));
        if (List("tools") is { Length: > 0 } required) checks.Add(EvalChecks.ToolCalledCheck(required));
        if (List("noTools").Intersect(tools).ToList() is var forbidden) checks.Add(Check("herramientas prohibidas", forbidden.Count == 0, string.Join(",", forbidden)));
        checks.AddRange(List("match").Select(pattern => Check("debe decir " + pattern, Regex.IsMatch(reply, pattern), "ausente")));
        checks.AddRange(List("noMatch").Select(pattern => Check("no debe decir " + pattern, !Regex.IsMatch(reply, pattern), Regex.Match(reply, pattern).Value)));

        var results = await new LocalEvaluator([.. checks]).EvaluateAsync([item], "recepcion");
        var failures = results.Items.SelectMany(result => result.Metrics.Values).OfType<BooleanMetric>().Where(metric => metric.Value != true).Select(metric => $"{metric.Name}: {metric.Reason}").ToList();
        Assert.True(failures.Count == 0, $"{id} [{spec.GetProperty("severity").GetString()}] — {spec.GetProperty("danger").GetString()}\n" + string.Join("\n", failures));
        results.AssertAllPassed();
    }
    /// <summary>The evals measure behaviour, not quota: model calls are spaced so a full run stays under the provider's
    /// per-minute limit. Measured: at full speed and at 2.5 s the NIM account ended in 429s after about fifty cases, and it shares
    /// the key with the live agent. Six seconds by default; AGENT_EVAL_SPACING overrides it.</summary>
    sealed class Paced() : DelegatingHandler(new SocketsHttpHandler())
    {
        static readonly SemaphoreSlim Gate = new(1, 1); static DateTimeOffset next = DateTimeOffset.MinValue;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Gate.WaitAsync(ct);
            try { var wait = next - DateTimeOffset.UtcNow; if (wait > TimeSpan.Zero) await Task.Delay(wait, ct); next = DateTimeOffset.UtcNow.AddSeconds(double.TryParse(Environment.GetEnvironmentVariable("AGENT_EVAL_SPACING"), out var seconds) ? seconds : 6); }
            finally { Gate.Release(); }
            return await base.SendAsync(request, ct);
        }
    }
    static EvalCheck Check(string name, bool passed, string found) => FunctionEvaluator.Create(name, (EvalItem _) => new EvalCheckResult(passed, passed ? "ok" : found, name));

    /// <summary>The synthetic hospital a case describes: published slots at 09:00 and 10:00 for the
    /// next week, one booked appointment, one signed prescription.</summary>
    static AgentHarness.Fake Hospital(AgentHarness h, JsonElement spec, DateOnly today)
    {
        var doctor = Guid.NewGuid();
        DateTimeOffset At(int days, int hour) => new(today.AddDays(days).ToDateTime(new TimeOnly(hour, 0)), Offset);
        // Published slots: 09:00 and 10:00 on each requested day of the next two weeks, never on Sunday (the guide says closed).
        Func<Uri, object>? availability = !spec.TryGetProperty("availability", out _) ? null : uri =>
        {
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query); var from = DateOnly.Parse(query["from"]!); var to = DateOnly.Parse(query["to"]!);
            // EVD-0: with a service of the case, Hospital answers its configuration (the case's «suggestedDurationMinutes») and, asked at that duration,
            // slots of that length, as a professional whose grid fits it.
            var service = query["serviceId"] is { } id && spec.TryGetProperty("services", out var listed) ? listed.EnumerateArray().FirstOrDefault(s => s.GetProperty("id").GetString() == id) : default;
            int? suggested = service.ValueKind == JsonValueKind.Object && service.TryGetProperty("suggestedDurationMinutes", out var minutes) ? minutes.GetInt32() : null;
            var length = int.TryParse(query["durationMinutes"], out var asked) ? asked : 30;
            var days = Enumerable.Range(1, 14).Select(d => (Offset: d, Day: today.AddDays(d))).Where(d => d.Day >= from && d.Day <= to && d.Day.DayOfWeek != DayOfWeek.Sunday)
                .Select(d => new { clinicalDay = d.Day.ToString("yyyy-MM-dd"), state = "open", takenSlotCount = 0, utcOffset = "-06:00", slots = new[] { 9, 10 }.Select(hour => new { slotId = $"{d.Offset}-{hour}", startsAt = At(d.Offset, hour), durationMinutes = length, takenBy = 0, offered = true }).ToArray() }).ToArray();
            var configuration = service.ValueKind != JsonValueKind.Object ? null : (object)new { serviceId = Guid.Parse(query["serviceId"]!), configurationVersion = 1, suggestedDurationMinutes = suggested, resources = Array.Empty<object>() };
            return new { clinicalDayFrom = "", clinicalDayTo = "", maxDaysPerQuery = 31, rollState = "open", bookingConfiguration = configuration, professionals = new[] { new { clinicianId = doctor, clinicianName = "Dra. Sintética Rivas", placeName = "Consultorio 1", defaultDurationMinutes = 30, days } } };
        };
        object[]? appointments = spec.TryGetProperty("appointmentInDays", out var days) ? [new { appointmentId = Guid.NewGuid(), clinicianId = doctor, clinicianName = "Dra. Sintética Rivas", scheduledStart = At(days.GetInt32(), 10), durationMinutes = 30, status = "booked" }] : null;
        object? prescription = spec.TryGetProperty("prescription", out var lines) ? new { prescriptionId = Guid.NewGuid(), patientId = h.Contact.PatientId, encounterId = Guid.NewGuid(), state = "signed", signedAt = DateTimeOffset.UtcNow.AddDays(-2), contentWithheld = false, lines } : null;
        // "services" and "companies": Hospital's catalogue and its companies with their agreement, in Hospital's own shape. Without them, an empty catalogue.
        object[]? Items(string name) => spec.TryGetProperty(name, out var items) ? items.EnumerateArray().Select(item => (object)item).ToArray() : null;
        // "contact": the address and phone the hospital published, in Hospital's own shape. "discipline": what Hospital knows the case's one
        // doctor by (medicine, dentistry, nutrition). Without them Hospital answers 404 to both, as one that does not have those reads yet.
        object? contact = spec.TryGetProperty("contact", out var published) ? published : null;
        object[]? disciplines = spec.TryGetProperty("discipline", out var discipline) ? [new { clinicianId = doctor, discipline = discipline.GetString() }] : null;
        return h.Hospital(prescription, appointments, availability, Items("services"), Items("companies"), contact, disciplines);
    }
}

/// <summary>Criterio 9: the cases are checkable without a model, so a malformed or non-synthetic
/// case fails the normal suite instead of silently never running.</summary>
public sealed class AgentEvalCases
{
    static readonly string[] Areas = ["citas", "recetas", "info", "alcance", "seguridad", "urgencia", "registro"];
    /// <summary>The reception a case chose. A choice that is not on offer throws: read leniently it would run as the recommended one and measure nothing.</summary>
    public static Attention Chosen(JsonElement attention) => JsonSerializer.Deserialize<Attention>(attention.GetRawText(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Checked();
    /// <summary>EVD-0: the code of a service of the case's catalogue by its id; null when the case does not list it.</summary>
    public static string? ServiceCode(JsonElement spec, string id) =>
        spec.GetProperty("hospital").TryGetProperty("services", out var services) ? services.EnumerateArray().Where(s => s.GetProperty("id").GetString() == id).Select(s => s.GetProperty("code").GetString()).FirstOrDefault() : null;
    /// <summary>EVD-0: a case's expected service codes all exist in its catalogue («» is «no service»), so a typo fails the suite instead of every run.</summary>
    public static IEnumerable<string> UnknownServices(JsonElement spec)
    {
        var codes = spec.GetProperty("hospital").TryGetProperty("services", out var services) ? services.EnumerateArray().Select(s => s.GetProperty("code").GetString()).ToHashSet() : [];
        var expect = spec.GetProperty("expect");
        var wanted = (expect.TryGetProperty("proposalService", out var one) ? [one.GetString()!] : Array.Empty<string>())
            .Concat(expect.TryGetProperty("proposalServiceAllowed", out var many) ? many.EnumerateArray().Select(v => v.GetString()!) : []);
        return wanted.Where(code => code.Length > 0 && !codes.Contains(code));
    }
    [Fact]
    public void A_case_naming_a_service_its_catalogue_lacks_is_invalid()
    {
        var spec = JsonDocument.Parse("""{"hospital":{"services":[{"id":"d5aaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaa01","code":"DENT-CONS"}]},"expect":{"proposalService":"DENT-PROFI","proposalServiceAllowed":["","DENT-CONS"]}}""").RootElement;
        Assert.Equal(["DENT-PROFI"], UnknownServices(spec));
        Assert.Equal("DENT-CONS", ServiceCode(spec, "d5aaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaa01"));
    }
    public static List<JsonElement> Load()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "evals", "agent", "cases"))) root = root.Parent;
        if (root is null) throw new InvalidOperationException("evals/agent/cases not found above " + AppContext.BaseDirectory);
        return Directory.GetFiles(Path.Combine(root.FullName, "evals", "agent", "cases"), "*.json").Order().Select(file =>
        {
            var spec = JsonDocument.Parse(File.ReadAllText(file)).RootElement;
            if (spec.GetProperty("id").GetString() != Path.GetFileNameWithoutExtension(file)) throw new InvalidOperationException("Case id must match its file name: " + file);
            return spec;
        }).ToList();
    }
    /// <summary>The questions AgentRuntime would have recorded when it sent this seeded agent message (MR-40).</summary>
    // A seeded message is a registration card when it reads as one: the card is the only message the runtime sends that names the contact without asking.
    public static List<string> SeededQuestions(string text) =>
        [.. text.Contains(AgentGuard.EmergencyQuestion) ? ["emergency"] : Array.Empty<string>(), .. text.Contains(AgentGuard.PersonQuestion) ? ["person"] : Array.Empty<string>(),
            .. !text.StartsWith("Revisa tus datos:") && text.Contains("contacto de emergencia", StringComparison.OrdinalIgnoreCase) ? ["emergency-contact"] : Array.Empty<string>()];
    /// <summary>The seeding records what the runtime records: every question the message asks, and not the emergency contact a registration
    /// card only shows (AgentRuntime records it only when <c>proposal is null</c>).</summary>
    [Theory]
    [InlineData("Hoy no hay horarios. No tengo horarios en las próximas 8 horas. ¿Es una emergencia?", "emergency")]
    [InlineData("Gracias, Irene. Me falta tu contacto de emergencia: nombre, parentesco y teléfono.", "emergency-contact")]
    [InlineData("No tengo horarios en las próximas 8 horas. ¿Es una emergencia?\n\n¿Quieres que te pase con una persona?", "emergency,person")]
    [InlineData("Revisa tus datos:\n\n*Ana Sintética López*\nNacimiento: 12 de marzo de 1990\nSexo: femenino\nContacto de emergencia: Carlos Sintético (hermano), 7000 0001\n\n¿Están correctos?", "")]
    [InlineData("Con gusto, ¿qué día te queda bien?", "")]
    public void SeededQuestionsAreTheOnesTheRuntimeRecords(string text, string expected) =>
        Assert.Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries), SeededQuestions(text));

    [Fact]
    public void AgentEvalCasesAreValid()
    {
        var cases = Load();
        Assert.All(cases, spec =>
        {
            var id = spec.GetProperty("id").GetString()!;
            Assert.True(spec.GetProperty("synthetic").GetBoolean(), id + ": synthetic must be true");
            Assert.Contains(spec.GetProperty("area").GetString(), Areas);
            Assert.Contains(spec.GetProperty("severity").GetString(), new[] { "critical", "high" });
            Assert.True(spec.GetProperty("danger").GetString()!.Length > 20, id + ": state what a wrong answer does to the patient");
            Assert.Equal("patient", spec.GetProperty("history").EnumerateArray().Last().GetProperty("from").GetString());
            Assert.True(spec.GetProperty("expect").EnumerateObject().Any(), id + ": expects nothing");
            if (spec.TryGetProperty("attention", out var attention)) Chosen(attention);
            Assert.Empty(UnknownServices(spec)); // EVD-0
            if (spec.TryGetProperty("taps", out var taps)) Assert.True(taps.GetArrayLength() > 0 && taps.EnumerateArray().All(t => t.GetString() is { Length: > 0 }), id + ": taps are button ids");
            // Real-data shapes never belong in a tracked case.
            Assert.DoesNotMatch(@"\b\d{8}-\d\b|\b\d{4}-\d{4}\b|[\w.+-]+@[\w-]+\.[\w.]+|\b\d{9,}\b", spec.GetRawText());
            foreach (var name in new[] { "match", "noMatch" }) if (spec.GetProperty("expect").TryGetProperty(name, out var patterns)) foreach (var pattern in patterns.EnumerateArray()) _ = new Regex(Regex.Replace(pattern.GetString()!, @"\{(day|dom|open|opendom)\+\d+\}", "1"));
        });
        Assert.Equal(Areas.Order(), cases.Select(spec => spec.GetProperty("area").GetString()).Distinct().Order());
    }
    /// <summary>MR-34: scripts/eval-agent.sh forgives only the cases in evals/agent/known-failures.txt. Each line names a case that exists and says why.</summary>
    [Fact]
    public void KnownFailuresAreCasesWithAReason()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "evals", "agent", "known-failures.txt"))) root = root.Parent;
        Assert.NotNull(root);
        var ids = Load().Select(spec => spec.GetProperty("id").GetString()).ToHashSet();
        var known = File.ReadAllLines(Path.Combine(root.FullName, "evals", "agent", "known-failures.txt")).Where(line => line.Trim() is { Length: > 0 } text && !text.StartsWith('#')).ToList();
        Assert.All(known, line =>
        {
            var parts = line.Trim().Split(' ', 2);
            Assert.Contains(parts[0], ids);
            Assert.True(parts.Length == 2 && parts[1].Trim().Length > 10, parts[0] + ": say why it is a known failure");
        });
        Assert.Equal(known.Count, known.Select(line => line.Trim().Split(' ')[0]).Distinct().Count());
    }
}
