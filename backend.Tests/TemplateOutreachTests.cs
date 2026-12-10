using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Recepcion;
using Recepcion.Integrations;
using Xunit;

/// <summary>D5 · RCT (docs/recontacto-con-plantilla.md): a person sends a catalogue template from a conversation whose window is closed,
/// through the handlers MapWhatsApp registers, the real KapsoClient and HospitalClient over doubles, and the test PostgreSQL.</summary>
public sealed class TemplateOutreachTests : IAsyncLifetime
{
    readonly AgentHarness h = new();
    public async Task InitializeAsync()
    {
        await h.Start();
        h.Contact.PatientId = Guid.NewGuid(); h.Contact.ReminderConsentAt = DateTimeOffset.UtcNow.AddDays(-3);
        h.Conversation.LastInboundAt = DateTimeOffset.UtcNow.AddHours(-30); h.Conversation.Status = "human"; h.Conversation.AssignedTo = null;
        await h.Db.SaveChangesAsync();
    }
    public Task DisposeAsync() => h.DisposeAsync().AsTask();

    static readonly CurrentUser Staff = new() { Subject = "staff-1", Role = "reception", Name = "Recepción Sintética" };

    // ---------------- RCT-1, AVC-1: the catalogue in the repo and its validator ----------------
    static JsonObject RepoTemplate(string file)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "integrations", "kapso", "templates"))) root = root.Parent;
        var template = JsonNode.Parse(File.ReadAllText(Path.Combine(root!.FullName, "integrations", "kapso", "templates", file)))!.AsObject();
        template["status"] = "APPROVED"; return template;
    }
    public static TheoryData<string, string> Mutations()
    {
        var data = new TheoryData<string, string>();
        foreach (var entry in TemplateCatalog.All)
            foreach (var mutation in new[] { "none", "other parameter", "missing parameter", "HEADER", "BUTTONS", "URL", "MARKETING", "PENDING", "POSITIONAL", "no BAJA", "no FOOTER" })
                data.Add(entry.Name, mutation);
        return data;
    }
    [Theory]
    [MemberData(nameof(Mutations))]
    public void Catalog_json_is_valid_and_each_mutation_is_refused(string name, string mutation)
    {
        var entry = TemplateCatalog.All.Single(x => x.Name == name);
        var template = RepoTemplate(entry.File);
        Assert.Equal((entry.Name, "es", "UTILITY", "NAMED"), ((string?)template["name"], (string?)template["language"], (string?)template["category"], (string?)template["parameter_format"]));
        Assert.Equal(entry.Body, (string?)template["components"]![0]!["text"]);
        var components = template["components"]!.AsArray(); var body = components[0]!.AsObject();
        switch (mutation)
        {
            case "other parameter": body["text"] = (string?)body["text"] + " {{doctor}}"; break;
            case "missing parameter": body["text"] = ((string?)body["text"])!.Replace("{{hospital}}", "la clínica"); break;
            case "HEADER": components.Insert(0, new JsonObject { ["type"] = "HEADER", ["format"] = "TEXT", ["text"] = "Aviso" }); break;
            case "BUTTONS": components.Add(new JsonObject { ["type"] = "BUTTONS", ["buttons"] = new JsonArray(new JsonObject { ["type"] = "QUICK_REPLY", ["text"] = "Confirmar" }) }); break;
            case "URL": body["text"] = (string?)body["text"] + " https://example.invalid/x"; break;
            case "MARKETING": template["category"] = "MARKETING"; break;
            case "PENDING": template["status"] = "PENDING"; break;
            case "POSITIONAL": template["parameter_format"] = "POSITIONAL"; break;
            case "no BAJA": components[1]!["text"] = "Gracias."; break;
            case "no FOOTER": components.RemoveAt(1); break;
        }
        Assert.Equal(mutation == "none", KapsoClient.CatalogTemplate(JsonSerializer.SerializeToElement(template), entry));
        // Each file is valid only as its own entry: another entry's parameters never pass.
        if (mutation == "none")
            foreach (var other in TemplateCatalog.All.Where(x => !x.Parameters.Order().SequenceEqual(entry.Parameters.Order())))
                Assert.False(KapsoClient.CatalogTemplate(JsonSerializer.SerializeToElement(template), other));
    }

    // ---------------- Doubles ----------------
    /// <summary>Kapso: the number's WABA, the WABA's template list (whatever <see cref="Listed"/> holds at the time of each read) and the sends.</summary>
    sealed class Kapso
    {
        public readonly Dictionary<string, string> Wabas = [];
        public Func<string, object[]> Listed = _ => [];
        public readonly List<string> TemplateReads = []; public readonly List<JsonElement> Sends = [];
        public Func<HttpRequestMessage, CrmDb?, Task<HttpResponseMessage>>? OnSend;
        public AgentHarness.Fake Handler(AgentHarness h) => new(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.StartsWith("/platform/v1/whatsapp/phone_numbers/")) return AgentHarness.Json(new { data = new { business_account_id = Wabas[path.Split('/')[^1]] } });
            if (path.EndsWith("/message_templates")) { var waba = path.Split('/')[^2]; TemplateReads.Add(waba); return AgentHarness.Json(new { data = Listed(waba) }); }
            if (path.EndsWith("/messages") && request.Method == HttpMethod.Post)
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync()); Sends.Add(body.RootElement.Clone());
                return OnSend is null ? AgentHarness.KapsoSent("wamid.out-" + Guid.NewGuid(), "50370000000") : await OnSend(request, null);
            }
            throw new InvalidOperationException("Unexpected Kapso request " + path);
        });
        public int Posts => Sends.Count;
    }
    static object Template(CatalogEntry entry, string status = "APPROVED", string category = "UTILITY", bool header = false) => new
    {
        name = entry.Name, language = "es", status, category, parameter_format = "NAMED",
        components = (header ? new object[] { new { type = "HEADER", format = "TEXT", text = "Aviso" } } : []).Concat(new object[] { new { type = "BODY", text = entry.Body }, new { type = "FOOTER", text = "Si no deseas recibir estos mensajes, responde BAJA." } }).ToArray()
    };
    static object[] AllApproved() => TemplateCatalog.All.Select(e => Template(e)).ToArray();

    Kapso NewKapso() { var k = new Kapso { Listed = _ => AllApproved() }; return k; }
    async Task<string> Waba(Kapso k, string waba = "waba-a")
    {
        var channel = await h.Db.Channels.SingleAsync(x => x.Id == h.Conversation.ChannelId); k.Wabas[channel.PhoneNumberId] = waba; return channel.PhoneNumberId;
    }
    IConfiguration Config(bool gate = true, Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>(extra ?? []); if (gate) settings["TEMPLATE_OUTREACH_ENABLED"] = "true";
        settings["SEND_ENABLED"] = "false"; return h.Config(settings);
    }
    string Bearer() => "e30." + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { tenant_id = h.Scope.Id, exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds() })).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".person";
    /// <summary>Hospital: the linked patient and their appointments in the range; every read records whose token it carried.</summary>
    AgentHarness.Fake Hospital(object[] rows, List<string>? tokens = null, string? phone = null) => new(request =>
    {
        tokens?.Add(request.Headers.Authorization?.Parameter ?? "");
        var path = request.RequestUri!.AbsolutePath;
        if (path.StartsWith("/v1/patients/")) return Task.FromResult(AgentHarness.Json(new { patientId = h.Contact.PatientId, givenNames = "Paciente", familyNames = "Sintético", phone = phone ?? h.Contact.Phone }));
        if (path.StartsWith("/v1/agenda/patients/")) return Task.FromResult(AgentHarness.Json(new { rows }));
        throw new InvalidOperationException("Unexpected Hospital request " + path);
    });
    static object Row(Guid id, DateTimeOffset start, string status = "booked") => new { appointmentId = id, scheduledStart = start, durationMinutes = 30, clinicianName = "Dra. Sintética", status, visitKind = "follow-up" };

    HttpContext Ctx(string? key = null) { var ctx = new DefaultHttpContext(); if (key is not null) ctx.Request.Headers["Idempotency-Key"] = key; ctx.Request.Headers.Authorization = "Bearer " + Bearer(); return ctx; }
    Task<IResult> Post(Kapso k, string key, string name, Guid? appointment = null, AgentHarness.Fake? hospital = null, CurrentUser? user = null, IConfiguration? config = null, CrmDb? db = null, Guid? conversation = null, TenantScope? scope = null)
    {
        var c = config ?? Config(); var kapso = new KapsoClient(new HttpClient(k.Handler(h)), c); var database = db ?? h.Db; var tenant = scope ?? h.Scope;
        return WhatsAppEndpoints.SendTemplate(conversation ?? h.Conversation.Id, new TemplateInput(name, appointment), Ctx(key), database, tenant, user ?? Staff, kapso,
            new HospitalClient(new HttpClient(hospital ?? Hospital([])), c), c, new ConversationService(database, tenant, kapso), CancellationToken.None);
    }
    Task<IResult> Get(Kapso k, AgentHarness.Fake? hospital = null, IConfiguration? config = null)
    {
        var c = config ?? Config(); var kapso = new KapsoClient(new HttpClient(k.Handler(h)), c);
        return WhatsAppEndpoints.Templates(h.Conversation.Id, Ctx(), h.Db, h.Scope, Staff, kapso, new HospitalClient(new HttpClient(hospital ?? Hospital([])), c), c, new ConversationService(h.Db, h.Scope, kapso), CancellationToken.None);
    }
    static int Code(IResult r) => ((IStatusCodeHttpResult)r).StatusCode ?? 200;
    static string Title(IResult r) => JsonSerializer.SerializeToElement(((IValueHttpResult)r).Value).GetProperty("title").GetString()!;
    static Message Sent(IResult r) => Assert.IsType<Message>(((IValueHttpResult)r).Value);
    async Task<(int Messages, int Audits, int Activities, string Status, string? AssignedTo, long Revision)> Effects()
    {
        await using var other = h.NewContext(); var c = await h.Fresh();
        return (await other.Messages.CountAsync(m => m.Type == "template"), await other.Audits.CountAsync(), await other.Activities.CountAsync(), c.Status, c.AssignedTo, c.Revision);
    }

    // ---------------- RCT-2 ----------------
    [Fact]
    public async Task Listing_reads_the_conversations_waba_once()
    {
        var k = new Kapso();
        // Two numbers of this hospital, each on its own WABA: the conversation's number decides.
        var other = new Channel { TenantId = h.Scope.Id, Name = "Otro", PhoneNumberId = Guid.NewGuid().ToString("N"), Enabled = true }; h.Db.Add(other); await h.Db.SaveChangesAsync();
        k.Wabas[other.PhoneNumberId] = "waba-other"; await Waba(k, "waba-mine");
        k.Listed = waba => waba != "waba-mine" ? AllApproved() : [Template(TemplateCatalog.Seguimiento), Template(TemplateCatalog.Presupuesto, "PENDING"),
            new { name = "promo_marketing_v1", language = "es", status = "REJECTED", category = "MARKETING", parameter_format = "NAMED", components = Array.Empty<object>() }];

        var answer = JsonSerializer.SerializeToElement(((IValueHttpResult)await Get(k)).Value);

        Assert.Equal(["waba-mine"], k.TemplateReads);
        Assert.True(answer.GetProperty("enabled").GetBoolean());
        var rows = answer.GetProperty("templates").EnumerateArray().Select(t => (t.GetProperty("name").GetString(), t.GetProperty("status").GetString(), t.GetProperty("ready").GetBoolean())).ToList();
        Assert.Equal([(TemplateCatalog.Seguimiento.Name, "APPROVED", true), (TemplateCatalog.Presupuesto.Name, "PENDING", false), (TemplateCatalog.Novedad.Name, "NOT_FOUND", false)], rows);
        Assert.StartsWith("Hola, te escribimos de *Hospital Sintético*", answer.GetProperty("templates")[0].GetProperty("preview").GetString());
        Assert.Equal(0, k.Posts);
    }

    // ---------------- RCT-3 ----------------
    [Fact]
    public async Task Send_carries_only_catalog_parameters()
    {
        var k = NewKapso(); await Waba(k);
        var appointment = Guid.NewGuid(); var start = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3).AddHours(15), TimeSpan.Zero);
        var tokens = new List<string>();

        var result = await Post(k, "rct3-" + Guid.NewGuid(), TemplateCatalog.Novedad.Name, appointment, Hospital([Row(appointment, start)], tokens));

        var send = Assert.Single(k.Sends);
        Assert.Equal("template", send.GetProperty("type").GetString());
        var template = send.GetProperty("template");
        Assert.Equal((TemplateCatalog.Novedad.Name, "es"), (template.GetProperty("name").GetString(), template.GetProperty("language").GetProperty("code").GetString()));
        var (date, time) = ReminderRules.Local(start, "America/El_Salvador");
        var parameters = template.GetProperty("components")[0].GetProperty("parameters").EnumerateArray().Select(p => (p.GetProperty("parameter_name").GetString(), p.GetProperty("text").GetString())).ToList();
        Assert.Equal([("hospital", "Hospital Sintético"), ("fecha", date), ("hora", time)], parameters);
        Assert.Equal(1, template.GetProperty("components").GetArrayLength());
        Assert.All(tokens, t => Assert.EndsWith(".person", t)); // MR-11: the appointment was read with the person's token
        Assert.Equal($"Hola, hay una novedad sobre tu cita en *Hospital Sintético* del {date} a las {time}. Responde a este mensaje para coordinar.", Sent(result).Body);
        Assert.Equal("+50370000000", send.GetProperty("to").GetString());
    }

    // ---------------- RCT-4 ----------------
    [Theory]
    [InlineData("other patient")]
    [InlineData("unlinked")]
    [InlineData("other phone")]
    [InlineData("past")]
    [InlineData("on another template")]
    [InlineData("missing")]
    public async Task Appointment_must_be_this_patients_future_one(string which)
    {
        var k = NewKapso(); await Waba(k);
        var mine = Guid.NewGuid(); var future = DateTimeOffset.UtcNow.AddDays(2); var past = DateTimeOffset.UtcNow.AddHours(-2);
        var rows = new[] { Row(mine, which == "past" ? past : future) };
        if (which == "unlinked") { h.Contact.PatientId = null; await h.Db.SaveChangesAsync(); }
        var (name, appointment) = which switch
        {
            "other patient" => (TemplateCatalog.Novedad.Name, (Guid?)Guid.NewGuid()),
            "on another template" => (TemplateCatalog.Seguimiento.Name, mine),
            "missing" => (TemplateCatalog.Novedad.Name, null),
            _ => (TemplateCatalog.Novedad.Name, mine),
        };
        var before = await Effects();

        await Assert.ThrowsAsync<ArgumentException>(() => Post(k, "rct4-" + Guid.NewGuid(), name, appointment, Hospital(rows, phone: which == "other phone" ? "50379999999" : null)));

        Assert.Equal(0, k.Posts);
        Assert.Equal(before, await Effects());
    }

    // ---------------- RCT-5 ----------------
    [Theory]
    [InlineData("PENDING", "La plantilla está pendiente de aprobación en Meta.")]
    [InlineData("REJECTED", "Meta rechazó la plantilla.")]
    [InlineData("PAUSED", "Meta pausó o deshabilitó la plantilla.")]
    [InlineData("DISABLED", "Meta pausó o deshabilitó la plantilla.")]
    [InlineData("NOT_FOUND", "La plantilla no existe en Meta para este número.")]
    [InlineData("MARKETING", "La plantilla no tiene la forma aprobada en Meta.")]
    [InlineData("HEADER", "La plantilla no tiene la forma aprobada en Meta.")]
    public async Task Template_not_ready_at_send_is_409_without_effects(string state, string title)
    {
        var k = NewKapso(); await Waba(k);
        var listing = JsonSerializer.SerializeToElement(((IValueHttpResult)await Get(k)).Value);
        Assert.True(listing.GetProperty("templates")[0].GetProperty("ready").GetBoolean()); // ready a moment before
        k.Listed = _ => state switch
        {
            "NOT_FOUND" => [],
            "MARKETING" => [Template(TemplateCatalog.Seguimiento, category: "MARKETING")],
            "HEADER" => [Template(TemplateCatalog.Seguimiento, header: true)],
            _ => [Template(TemplateCatalog.Seguimiento, state)],
        };
        var before = await Effects();

        var result = await Post(k, "rct5-" + Guid.NewGuid(), TemplateCatalog.Seguimiento.Name);

        Assert.Equal((409, title), (Code(result), Title(result)));
        Assert.Equal(0, k.Posts);
        Assert.Equal(before, await Effects());
    }

    // ---------------- RCT-6 ----------------
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task No_consent_is_409_and_changes_nothing(bool withdrawnByBaja)
    {
        var k = NewKapso(); await Waba(k);
        if (withdrawnByBaja)
        {
            await Webhook("BAJA");
            await using (var read = h.NewContext()) Assert.Null((await read.Contacts.AsNoTracking().SingleAsync(c => c.Id == h.Contact.Id)).ReminderConsentAt);
            // The BAJA opened the window; a day later it is closed again, and the consent is still gone.
            await h.Db.Conversations.Where(c => c.Id == h.Conversation.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.LastInboundAt, DateTimeOffset.UtcNow.AddHours(-25)));
        }
        else { h.Contact.ReminderConsentAt = null; await h.Db.SaveChangesAsync(); }
        var before = await Effects();

        var result = await Post(k, "rct6-" + Guid.NewGuid(), TemplateCatalog.Seguimiento.Name);

        Assert.Equal((409, "El paciente no ha autorizado mensajes por WhatsApp."), (Code(result), Title(result)));
        Assert.Equal(0, k.Posts);
        Assert.Equal(before, await Effects());
        Assert.False(JsonSerializer.SerializeToElement(((IValueHttpResult)await Get(k)).Value).GetProperty("consent").GetBoolean());
    }
    Task Webhook(string text) => h.Webhook(text);

    // ---------------- RCT-7 ----------------
    [Fact]
    public async Task Open_window_is_409()
    {
        var k = NewKapso(); await Waba(k);
        h.Conversation.LastInboundAt = DateTimeOffset.UtcNow.AddHours(-1); await h.Db.SaveChangesAsync();
        var before = await Effects();

        var result = await Post(k, "rct7-" + Guid.NewGuid(), TemplateCatalog.Seguimiento.Name);

        Assert.Equal((409, "La ventana está abierta: responde con un mensaje normal."), (Code(result), Title(result)));
        Assert.Equal((0, before), (k.Posts, await Effects()));
    }

    // ---------------- RCT-8 ----------------
    [Fact]
    public async Task RB1_a_replayed_key_answers_the_original()
    {
        var k = NewKapso(); await Waba(k); const string key = "retry:aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
        var first = Sent(await Post(k, key, TemplateCatalog.Seguimiento.Name));
        var before = await Effects();

        var again = Sent(await Post(k, key, TemplateCatalog.Seguimiento.Name, user: new CurrentUser { Subject = "admin-2", Role = "admin", Name = "Otra Administración" }));

        Assert.Equal(first.Id, again.Id);
        Assert.Equal((1, before), (k.Posts, await Effects()));
    }
    [Fact]
    public async Task RB1_key_reused_with_other_body_is_400()
    {
        var k = NewKapso(); await Waba(k); const string key = "retry:bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";
        await Post(k, key, TemplateCatalog.Seguimiento.Name);
        var before = await Effects();

        var error = await Assert.ThrowsAsync<ArgumentException>(() => Post(k, key, TemplateCatalog.Presupuesto.Name));

        Assert.Equal("Clave de envío reutilizada", error.Message);
        Assert.Equal((1, before), (k.Posts, await Effects()));
    }
    [Fact]
    public async Task RB1_two_simultaneous_retries_send_once()
    {
        var k = NewKapso(); await Waba(k); const string key = "retry:cccccccc-cccc-4ccc-8ccc-cccccccccccc";
        k.OnSend = async (_, _) => { await Task.Delay(300); return AgentHarness.KapsoSent("wamid.out-" + Guid.NewGuid(), "50370000000"); };
        await using var a = h.NewContext(); await using var b = h.NewContext();

        var results = await Task.WhenAll(
            Post(k, key, TemplateCatalog.Seguimiento.Name, db: a),
            Post(k, key, TemplateCatalog.Seguimiento.Name, user: new CurrentUser { Subject = "admin-3", Role = "admin", Name = "Otra" }, db: b));

        Assert.Single(results.Select(r => Sent(r).Id).Distinct());
        Assert.Equal(1, k.Posts);
        await using var read = h.NewContext();
        var audit = Assert.Single(await read.Audits.AsNoTracking().Where(x => x.Action == "message.template_sent").ToListAsync());
        Assert.Equal(audit.Actor, (await h.Fresh()).AssignedTo);
    }

    // ---------------- RCT-9, RCT-12 ----------------
    [Fact]
    public async Task Send_is_audited_before_kapso_is_called()
    {
        var k = NewKapso(); await Waba(k); const string key = "rct9-dddddddd";
        var seen = new List<(bool Audit, bool Activity, string? Body, string? Status)>();
        k.OnSend = async (_, _) =>
        {
            await using var other = h.NewContext();
            var m = await other.Messages.AsNoTracking().SingleOrDefaultAsync(x => x.RequestKey == key);
            seen.Add((await other.Audits.AnyAsync(x => x.Action == "message.template_sent" && x.Actor == "staff-1" && x.Resource == m!.Id.ToString()),
                await other.Activities.AnyAsync(x => x.Kind == "response" && x.MessageId == m!.Id && x.ActorSubject == "staff-1"), m?.Body, m?.Sender + "/" + m?.Type));
            return AgentHarness.KapsoSent("wamid.out-1", "50370000000");
        };

        var message = Sent(await Post(k, key, TemplateCatalog.Seguimiento.Name));

        var preview = "Hola, te escribimos de *Hospital Sintético* para dar seguimiento a tu mensaje. Responde aquí cuando puedas y seguimos la conversación.";
        Assert.Equal([(true, true, preview, "human/template")], seen);
        Assert.Equal(("sent", "wamid.out-1", key), (message.Status, message.ExternalId, message.RequestKey));
        await using var read = h.NewContext();
        Assert.Equal("Plantilla «Retomar conversación» enviada por WhatsApp.", (await read.Activities.AsNoTracking().SingleAsync(x => x.MessageId == message.Id && x.Kind == "response")).Body);
        var conv = await h.Fresh();
        Assert.Equal(("human", "staff-1"), (conv.Status, conv.AssignedTo)); // RCT-12: sending takes the conversation, as replying does
        Assert.False(Rules.WithinWindow(conv.LastInboundAt, DateTimeOffset.UtcNow)); // and the window stays closed
    }

    // ---------------- RCT-10 ----------------
    [Theory]
    [InlineData("400", "failed", "WhatsApp rechazó el envío; el mensaje no salió.")]
    [InlineData("401", "failed", "Recepción no está autorizada en WhatsApp; revise la conexión del canal.")]
    [InlineData("429", "failed", "WhatsApp limitó los envíos; el mensaje no salió. Inténtelo en unos minutos.")]
    [InlineData("500", "uncertain", "Entrega sin confirmar. Compruebe WhatsApp antes de volver a enviar.")]
    [InlineData("timeout", "uncertain", "Entrega sin confirmar. Compruebe WhatsApp antes de volver a enviar.")]
    [InlineData("no id", "uncertain", "Entrega sin confirmar. Compruebe WhatsApp antes de volver a enviar.")]
    public async Task Kapso_failures_are_failed_or_uncertain_and_never_retried(string answer, string status, string note)
    {
        var k = NewKapso(); await Waba(k);
        k.OnSend = (_, _) => answer switch
        {
            "timeout" => throw new TaskCanceledException("timeout"),
            "no id" => Task.FromResult(AgentHarness.Json(new { messaging_product = "whatsapp" })),
            _ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)int.Parse(answer, CultureInfo.InvariantCulture)) { Content = new StringContent("{}") }),
        };

        var message = Sent(await Post(k, "rct10-" + Guid.NewGuid(), TemplateCatalog.Seguimiento.Name));

        Assert.Equal((status, 1), (message.Status, k.Posts));
        await using var read = h.NewContext();
        Assert.Equal(note, (await read.Activities.AsNoTracking().Where(x => x.ConversationId == h.Conversation.Id && x.Kind == "delivery").SingleAsync()).Body);
        Assert.Equal(1, await read.Audits.CountAsync(x => x.Action == "message.template_sent"));
    }

    // ---------------- RCT-11 ----------------
    [Theory]
    [InlineData("sent", true)]
    [InlineData("uncertain", true)]
    [InlineData("failed", false)]
    public async Task Second_template_within_24h_without_reply_is_409(string firstOutcome, bool refused)
    {
        var k = NewKapso(); await Waba(k);
        if (firstOutcome != "sent") k.OnSend = (_, _) => Task.FromResult(new HttpResponseMessage(firstOutcome == "failed" ? HttpStatusCode.BadRequest : HttpStatusCode.InternalServerError) { Content = new StringContent("{}") });
        Assert.Equal(firstOutcome, Sent(await Post(k, "rct11-a-" + Guid.NewGuid(), TemplateCatalog.Seguimiento.Name)).Status);
        k.OnSend = null; var before = await Effects();

        var second = await Post(k, "rct11-b-" + Guid.NewGuid(), TemplateCatalog.Presupuesto.Name);

        if (refused)
        {
            Assert.Equal((409, "Ya se envió una plantilla hoy; espera la respuesta del paciente."), (Code(second), Title(second)));
            Assert.Equal((1, before), (k.Posts, await Effects()));
        }
        else Assert.Equal(("sent", 2), (Sent(second).Status, k.Posts));
    }

    // ---------------- RCT-12 ----------------
    [Theory]
    [InlineData("assigned to me", true)]
    [InlineData("unassigned", true)]
    [InlineData("another receptionist's", false)]
    [InlineData("another's, as admin", true)]
    public async Task Only_who_may_reply_sends_and_sending_assigns(string which, bool sends)
    {
        var k = NewKapso(); await Waba(k);
        h.Conversation.AssignedTo = which switch { "assigned to me" => "staff-1", "unassigned" => null, _ => "staff-9" }; h.Conversation.Status = "agent"; await h.Db.SaveChangesAsync();
        var user = which == "another's, as admin" ? new CurrentUser { Subject = "admin-1", Role = "admin", Name = "Administración" } : Staff;
        var before = await Effects();

        if (!sends)
        {
            await Assert.ThrowsAsync<AccessDeniedException>(() => Post(k, "rct12-" + Guid.NewGuid(), TemplateCatalog.Seguimiento.Name, user: user));
            Assert.Equal((0, before), (k.Posts, await Effects()));
            return;
        }
        Sent(await Post(k, "rct12-" + Guid.NewGuid(), TemplateCatalog.Seguimiento.Name, user: user));
        var conv = await h.Fresh();
        Assert.Equal(("human", user.Subject, 1), (conv.Status, conv.AssignedTo, k.Posts));
    }
    [Fact]
    public async Task Another_hospitals_conversation_is_404()
    {
        var k = NewKapso(); await Waba(k);
        var otherTenant = new TenantScope { Id = Guid.NewGuid() }; h.Db.Tenants.Add(new Tenant { Id = otherTenant.Id, Name = "Otro Hospital" }); await h.Db.SaveChangesAsync();
        await using var theirs = h.NewDb(otherTenant);

        var result = await Post(k, "rct12-other-" + Guid.NewGuid(), TemplateCatalog.Seguimiento.Name, db: theirs, scope: otherTenant);

        Assert.Equal((404, 0), (Code(result), k.Posts));
    }

    // ---------------- RCT-13 ----------------
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Gate_off_is_409_and_listing_says_disabled(bool otherGatesOn)
    {
        var k = NewKapso(); await Waba(k);
        var config = Config(gate: false, extra: otherGatesOn ? new() { ["SEND_ENABLED"] = "true", ["KAPSO_MANUAL_SEND_ENABLED"] = "true", ["REMINDERS_SEND_ENABLED"] = "true" } : null);
        if (otherGatesOn) config = h.Config(new() { ["SEND_ENABLED"] = "true", ["KAPSO_MANUAL_SEND_ENABLED"] = "true", ["REMINDERS_SEND_ENABLED"] = "true" });
        var before = await Effects();

        var result = await Post(k, "rct13-" + Guid.NewGuid(), TemplateCatalog.Seguimiento.Name, config: config);
        var listing = JsonSerializer.SerializeToElement(((IValueHttpResult)await Get(k, config: config)).Value);

        Assert.Equal((409, "El envío de plantillas está en pausa."), (Code(result), Title(result)));
        Assert.False(listing.GetProperty("enabled").GetBoolean());
        Assert.Equal((0, 0, before), (k.Posts, k.TemplateReads.Count, await Effects()));
    }

    // ---------------- Review of round 1 (UX): what the inbox can tell apart ----------------
    /// <summary>A cancelled appointment and the one that replaced it are told apart by their state and service; the footer the patient reads is
    /// in the answer, so the preview can be literal.</summary>
    [Fact]
    public async Task Each_appointment_comes_with_its_state_and_service_and_each_template_with_its_footer()
    {
        var k = NewKapso(); await Waba(k);
        var cancelled = Guid.NewGuid(); var booked = Guid.NewGuid();
        var monday = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3).AddHours(16), TimeSpan.Zero);
        object[] rows = [new { appointmentId = cancelled, scheduledStart = monday, durationMinutes = 30, clinicianName = "Dra. Sintética", status = "cancelled-by-clinic", visitKind = "follow-up", service = new { serviceId = Guid.NewGuid(), serviceVersion = 1, name = "Profilaxis (limpieza dental)" } },
            Row(booked, monday.AddDays(3))];

        var answer = JsonSerializer.SerializeToElement(((IValueHttpResult)await Get(k, Hospital(rows))).Value);

        var listed = answer.GetProperty("appointments").EnumerateArray().Select(a => (a.GetProperty("appointmentId").GetGuid(), a.GetProperty("status").GetString(), a.GetProperty("service").ValueKind == JsonValueKind.String ? a.GetProperty("service").GetString() : null)).ToList();
        Assert.Equal([(cancelled, "cancelled-by-clinic", "Profilaxis (limpieza dental)"), (booked, "booked", null)], listed);
        Assert.All(answer.GetProperty("templates").EnumerateArray(), t => Assert.Equal("Si no deseas recibir estos mensajes, responde BAJA.", t.GetProperty("footer").GetString()));
    }

    [Fact]
    public async Task Meta_not_answering_is_a_reason_on_screen_not_an_error()
    {
        var k = NewKapso(); await Waba(k); k.Listed = _ => throw new HttpRequestException("Kapso down", null, HttpStatusCode.BadGateway);

        var result = await Get(k);

        Assert.Equal(200, Code(result));
        var answer = JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value);
        Assert.Equal("No se pudieron consultar las plantillas en Meta. Inténtelo de nuevo en unos minutos.", answer.GetProperty("templatesError").GetString());
        Assert.Empty(answer.GetProperty("templates").EnumerateArray());
    }

    /// <summary>Hospital refusing the person's token for the appointments only affects «novedad de cita»: the other templates stay offered.</summary>
    [Fact]
    public async Task Hospital_refusing_the_person_only_affects_the_appointment_template()
    {
        var k = NewKapso(); await Waba(k);
        var forbidden = new AgentHarness.Fake(request => Task.FromResult(request.RequestUri!.AbsolutePath.StartsWith("/v1/patients/")
            ? AgentHarness.Json(new { patientId = h.Contact.PatientId, givenNames = "Paciente", familyNames = "Sintético", phone = h.Contact.Phone }) : new HttpResponseMessage(HttpStatusCode.Forbidden)));

        var answer = JsonSerializer.SerializeToElement(((IValueHttpResult)await Get(k, forbidden)).Value);

        Assert.Equal("Su usuario no tiene permiso para consultar las citas en Hospital.", answer.GetProperty("appointmentsError").GetString());
        Assert.Contains(answer.GetProperty("templates").EnumerateArray(), t => t.GetProperty("name").GetString() == TemplateCatalog.Seguimiento.Name && t.GetProperty("ready").GetBoolean());
    }

    /// <summary>After a template today, the inbox says it is waiting for the patient instead of offering a send that RCT-11 would refuse.</summary>
    [Fact]
    public async Task After_a_template_today_the_listing_says_it_waits_for_the_answer()
    {
        var k = NewKapso(); await Waba(k);
        Assert.False(JsonSerializer.SerializeToElement(((IValueHttpResult)await Get(k)).Value).GetProperty("waiting").GetBoolean());

        Assert.Equal(200, Code(await Post(k, "wait-" + Guid.NewGuid(), TemplateCatalog.Seguimiento.Name)));

        Assert.True(JsonSerializer.SerializeToElement(((IValueHttpResult)await Get(k)).Value).GetProperty("waiting").GetBoolean());
    }
}
