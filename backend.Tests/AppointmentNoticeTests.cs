using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Recepcion;
using Recepcion.Integrations;
using Xunit;

/// <summary>D5 · AVC (docs/aviso-de-cambio-de-cita.md): the worker tells a patient when the clinic cancels or moves their appointment. Sync and
/// DispatchNotice are the real ones, with KapsoClient and HospitalClient over doubles that record path, body and order; Hospital's rows carry the
/// real shape of PatientAgendaRowResponse plus HD5-1's noticeState.</summary>
public sealed class AppointmentNoticeTests : IAsyncLifetime
{
    readonly AgentHarness h = new();
    static readonly Guid Doctor = Guid.NewGuid();
    readonly Guid appointment = Guid.NewGuid();
    readonly DateTimeOffset s1 = Hour(5, 15), s2 = Hour(6, 16), s3 = Hour(7, 9);
    static DateTimeOffset Hour(int days, int hour) => new(DateTime.UtcNow.Date.AddDays(days).AddHours(hour), TimeSpan.Zero);
    public async Task InitializeAsync()
    {
        await h.Start(); await h.Link();
        h.Contact.ReminderConsentAt = DateTimeOffset.UtcNow.AddDays(-10);
        var tenant = await h.Db.Tenants.SingleAsync(t => t.Id == h.Scope.Id);
        tenant.RemindersEnabled = true; tenant.ReminderChannelId = h.Conversation.ChannelId; tenant.ChangeNoticesEnabled = true;
        await h.Db.SaveChangesAsync();
    }
    public Task DisposeAsync() => h.DisposeAsync().AsTask();

    // ---------------- Doubles ----------------
    /// <summary>Hospital's rows for the patient, as they are at the time of each read.</summary>
    List<Dictionary<string, object?>> rows = [];
    readonly List<string> reads = [], notices = [], cancels = [];
    Func<HttpRequestMessage, HttpResponseMessage?>? hospitalAnswer;
    Func<Task>? insideReschedule;
    Dictionary<string, object?> Row(DateTimeOffset start, string status = "booked", string? noticeState = null, Guid? id = null) => new()
    {
        ["appointmentId"] = id ?? appointment, ["scheduledStart"] = start, ["durationMinutes"] = 30, ["clinicianId"] = Doctor, ["clinicianName"] = "Dra. Sintética",
        ["status"] = status, ["visitKind"] = "follow-up", ["noticeState"] = noticeState, ["service"] = null, ["resourceReservation"] = null,
    };
    AgentHarness.Fake Hospital() => new(async request =>
    {
        var path = request.RequestUri!.AbsolutePath;
        if (hospitalAnswer?.Invoke(request) is { } answer) return answer;
        if (path.StartsWith("/v1/patients/")) return AgentHarness.Json(new { patientId = h.Contact.PatientId, givenNames = "Paciente", familyNames = "Sintético", phone = h.Contact.Phone });
        if (path.StartsWith("/v1/agenda/patients/")) { lock (reads) reads.Add(request.RequestUri.Query); return AgentHarness.Json(new { rows = rows.ToArray() }); }
        if (path.EndsWith("/notice") && request.Method == HttpMethod.Post) { notices.Add(path + " " + await request.Content!.ReadAsStringAsync() + " " + request.Headers.Authorization?.Parameter); return new HttpResponseMessage(HttpStatusCode.NoContent); }
        if (path.EndsWith("/cancel") && request.Method == HttpMethod.Post) { cancels.Add(await request.Content!.ReadAsStringAsync()); rows = [Row(s1, "cancelled-by-patient")]; return new HttpResponseMessage(HttpStatusCode.NoContent); }
        if (path.EndsWith("/reschedule") && request.Method == HttpMethod.Post)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            rows = [Row(ReminderRules.Instant(body.RootElement.GetProperty("startsAt").GetDateTimeOffset()))];
            if (insideReschedule is not null) await insideReschedule(); // AVC-6 (b): the worker's pass lands between Hospital's answer and Recepción's
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
        if (path == "/v1/agenda/booking-options") return AgentHarness.Json(Availability(request.RequestUri));
        if (request.Method == HttpMethod.Get && path.StartsWith("/v1/agenda/") && Guid.TryParse(path["/v1/agenda/".Length..], out var one)) return AgentHarness.Json(new { appointmentId = one, patientId = h.Contact.PatientId, visitKind = "follow-up", status = "booked" });
        throw new InvalidOperationException("Unexpected Hospital request " + request.Method + " " + path);
    });
    static object Availability(Uri uri)
    {
        var day = DateOnly.Parse(System.Web.HttpUtility.ParseQueryString(uri.Query)["from"]!, CultureInfo.InvariantCulture);
        var slots = Enumerable.Range(8, 10).Select(hour => new { slotId = "s" + hour, startsAt = new DateTimeOffset(day.ToDateTime(new TimeOnly(hour, 0)), TimeSpan.Zero), durationMinutes = 30, takenBy = 0, offered = true }).ToArray();
        return new { clinicalDayFrom = "", clinicalDayTo = "", maxDaysPerQuery = 31, rollState = "open", professionals = new[] { new { clinicianId = Doctor, clinicianName = "Dra. Sintética", placeName = "", defaultDurationMinutes = 30, days = new[] { new { clinicalDay = day.ToString("yyyy-MM-dd"), state = "open", takenSlotCount = 0, utcOffset = "+00:00", slots } } } } };
    }
    /// <summary>Kapso: the WABA, its templates (approved unless <see cref="templateStatus"/> says otherwise) and every template send.</summary>
    readonly List<(string Name, string[] Parameters)> sends = [];
    string templateStatus = "APPROVED"; int templateReads;
    Func<HttpResponseMessage>? sendAnswer;
    AgentHarness.Fake Kapso() => new(async request =>
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.StartsWith("/platform/v1/whatsapp/phone_numbers/")) return AgentHarness.Json(new { data = new { business_account_id = "waba-a" } });
        if (path.EndsWith("/message_templates")) { Interlocked.Increment(ref templateReads); return AgentHarness.Json(new { data = TemplateCatalog.All.Select(e => new { name = e.Name, language = "es", status = templateStatus, category = "UTILITY", parameter_format = "NAMED", components = new object[] { new { type = "BODY", text = e.Body }, new { type = "FOOTER", text = "Si no deseas recibir estos mensajes, responde BAJA." } } }) }); }
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        var template = body.RootElement.GetProperty("template");
        lock (sends) sends.Add((template.GetProperty("name").GetString()!, template.GetProperty("components")[0].GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("parameter_name").GetString() + "=" + p.GetProperty("text").GetString()).ToArray()));
        return sendAnswer?.Invoke() ?? AgentHarness.KapsoSent("wamid.notice-" + Guid.NewGuid(), "50370000000");
    });
    static readonly Dictionary<string, string?> On = new() { ["REMINDERS_SEND_ENABLED"] = "true" };
    AppointmentReminderService Service(CrmDb? db = null, Dictionary<string, string?>? config = null)
    {
        var settings = h.Config(config ?? On); var kapso = new KapsoClient(new HttpClient(Kapso()), settings); var database = db ?? h.Db;
        return new(database, h.Scope, new HospitalClient(new HttpClient(Hospital()), settings), kapso, new ConversationService(database, h.Scope, kapso), settings);
    }
    async Task Pass(DateTimeOffset? now = null, AppointmentReminderService? service = null)
    {
        service ??= Service(); var at = now ?? DateTimeOffset.UtcNow;
        await service.Sync(at);
        await using var read = h.NewContext();
        foreach (var id in await read.AppointmentNotices.Where(n => n.Status == "pending").Select(n => n.Id).ToListAsync()) await service.DispatchNotice(id, at);
    }
    async Task<List<AppointmentNotice>> Notices() { await using var read = h.NewContext(); return await read.AppointmentNotices.AsNoTracking().OrderBy(n => n.CreatedAt).ThenBy(n => n.BaselineVersion).ToListAsync(); }
    static string[] Expected(DateTimeOffset start) { var (date, time) = ReminderRules.Local(start, "America/El_Salvador"); return ["hospital=Hospital Sintético", "fecha=" + date, "hora=" + time]; }

    // ---------------- AVC-2 ----------------
    [Fact]
    public async Task Clinic_cancellation_creates_one_notice_and_dispatch_sends_it()
    {
        rows = [Row(s1, "cancelled-by-clinic", "to-call")];

        await Pass(); await Pass();

        var (name, parameters) = Assert.Single(sends);
        Assert.Equal(TemplateCatalog.Cancelada.Name, name); Assert.Equal(Expected(s1), parameters);
        var notice = Assert.Single(await Notices());
        Assert.Equal(("cancelled", "sent", s1), (notice.Kind, notice.Status, notice.StartsAt));
        await using var read = h.NewContext();
        var message = await read.Messages.AsNoTracking().SingleAsync(m => m.Id == notice.MessageId);
        Assert.Equal(("system", "template", h.Conversation.Id), (message.Sender, message.Type, message.ConversationId));
        var (date, time) = ReminderRules.Local(s1, "America/El_Salvador");
        Assert.Equal($"Aviso automático: la clínica canceló la cita del {date[..5]} a las {time}.", (await read.Activities.AsNoTracking().SingleAsync(a => a.Kind == "appointment_notice")).Body);
    }

    // ---------------- AVC-3 ----------------
    [Theory]
    [InlineData("cancelled-by-patient", null)]
    [InlineData("entered-in-error", null)]
    [InlineData("no-show", null)]
    [InlineData("not-recorded", null)]
    [InlineData("cancelled-by-clinic", "notified")]
    [InlineData("cancelled-by-clinic", "no-contact-details")]
    [InlineData("cancelled-by-clinic", null)] // a Hospital without HD5-1 publishes no noticeState: nothing is guessed
    public async Task Never_notifies_other_cancellations(string status, string? noticeState)
    {
        rows = [Row(s1, status, noticeState)];
        await Pass();
        Assert.Empty(await Notices()); Assert.Empty(sends);
    }

    // ---------------- AVC-4 ----------------
    [Fact]
    public async Task Patient_cancelling_through_the_agent_is_not_notified()
    {
        rows = [Row(s1)]; await Pass();
        // The whole tap: «Cancelar cita» on the card, then «Confirmar»; Hospital then shows it cancelled by the patient.
        var noModel = new AgentHarness.Fake(_ => throw new InvalidOperationException("no model"));
        await h.Say("patient", $"CANCELAR {appointment}"); await h.Runtime(noModel, h.Sender(), Hospital()).Run(h.Job, CancellationToken.None);
        Assert.EndsWith("¿La cancelo?", h.Sent[^1]);
        await h.Say("patient", "CONFIRMAR " + Assert.Single(await h.Pending("proposal")).Code); await h.Runtime(noModel, h.Sender(), Hospital()).Run(h.Job, CancellationToken.None);
        Assert.Contains("\"cancelledByPatient\":true", Assert.Single(cancels));

        await Pass();

        Assert.Empty(await Notices()); Assert.Empty(sends);
    }

    // ---------------- AVC-5, AVC-7 ----------------
    [Fact]
    public async Task Move_outside_recepcion_notifies_the_new_start()
    {
        rows = [Row(s1)]; await Pass();
        Assert.Empty(await Notices()); // first sight: only the baseline (AVC-7)
        rows = [Row(s2)];

        await Pass(); await Pass();

        var (name, parameters) = Assert.Single(sends);
        Assert.Equal(TemplateCatalog.Movida.Name, name); Assert.Equal(Expected(s2), parameters);
        var notice = Assert.Single(await Notices());
        Assert.Equal(("moved", s1, s2, 0, "sent"), (notice.Kind, notice.PreviousStartsAt, notice.StartsAt, notice.BaselineVersion, notice.Status));
        await using var read = h.NewContext();
        var baseline = await read.AppointmentBaselines.AsNoTracking().SingleAsync(b => b.AppointmentId == appointment);
        Assert.Equal((s2, 1), (baseline.StartsAt, baseline.Version));
    }
    /// <summary>INV-AVC-1 (D5 ronda 2): the new baseline and its notice are one fact. A transient failure on the notice's INSERT leaves the old
    /// baseline, so the next pass sees the move again and tells it; adopting first and losing the notice would be silent forever.</summary>
    [Fact]
    public async Task A_failed_notice_insert_does_not_adopt_the_move_and_the_next_pass_tells_it()
    {
        rows = [Row(s1)]; await Pass();
        rows = [Row(s2)];

        await using (var failing = h.With(new FailsOnce("INSERT INTO \"AppointmentNotices\""))) await Pass(service: Service(failing));
        Assert.Empty(await Notices());
        await using (var read = h.NewContext())
        {
            var kept = await read.AppointmentBaselines.AsNoTracking().SingleAsync(b => b.AppointmentId == appointment); Assert.Equal((s1, 0), (kept.StartsAt, kept.Version));
            // One notice failure counted, not the whole sync aborted (ronda 3: a dropped connection is an NpgsqlException, neither DbUpdateException nor PostgresException).
            Assert.Equal("No se pudieron revisar los avisos de 1 contacto(s). Se volverá a intentar.", (await read.Tenants.AsNoTracking().SingleAsync(t => t.Id == h.Scope.Id)).ReminderSyncError);
        }

        await Pass();

        var (name, parameters) = Assert.Single(sends);
        Assert.Equal(TemplateCatalog.Movida.Name, name); Assert.Equal(Expected(s2), parameters);
        var notice = Assert.Single(await Notices());
        Assert.Equal(("moved", s1, s2, 0, "sent"), (notice.Kind, notice.PreviousStartsAt, notice.StartsAt, notice.BaselineVersion, notice.Status));
    }
    /// <summary>The first command whose text contains <paramref name="sql"/> (every one, unless <paramref name="once"/>) fails before it reaches the
    /// database, as a dropped connection would: an NpgsqlException, which EF wraps in DbUpdateException only inside SaveChanges.</summary>
    sealed class FailsOnce(string sql, bool once = true) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        bool failed;
        void Fail(System.Data.Common.DbCommand command) { if ((!once || !failed) && command.CommandText.Contains(sql)) { failed = true; throw new Npgsql.NpgsqlException("Fallo simulado: se cayó la conexión."); } }
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData data, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken ct = default)
        { Fail(command); return ValueTask.FromResult(result); }
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData data, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken ct = default)
        { Fail(command); return ValueTask.FromResult(result); }
    }
    [Fact]
    public async Task First_sight_records_baseline_and_only_cancellations_notify()
    {
        var other = Guid.NewGuid();
        rows = [Row(s1), Row(s2, "cancelled-by-clinic", "to-call", other)];

        await Pass();

        Assert.Equal([(TemplateCatalog.Cancelada.Name, Expected(s2))], sends.Select(x => (x.Name, x.Parameters)).ToList(), new SendComparer());
        await using var read = h.NewContext();
        Assert.Equal([appointment], await read.AppointmentBaselines.AsNoTracking().Select(b => b.AppointmentId).ToListAsync());
    }
    sealed class SendComparer : IEqualityComparer<(string, string[])> { public bool Equals((string, string[]) a, (string, string[]) b) => a.Item1 == b.Item1 && a.Item2.SequenceEqual(b.Item2); public int GetHashCode((string, string[]) x) => x.Item1.GetHashCode(); }

    // ---------------- AVC-6 ----------------
    HttpContext Staff()
    {
        var token = "e30." + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { tenant_id = h.Scope.Id, sub = "staff-1", exp = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds() })).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".synthetic";
        var ctx = new DefaultHttpContext(); ctx.Request.Headers.Authorization = "Bearer " + token; ctx.Request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString(); return ctx;
    }
    Task<IResult> DeskMoves(DateTimeOffset to) => HospitalEndpoints.ChangeAppointment(new AppointmentInput(h.Contact.Id, "reschedule", appointment, Doctor, to, 30), Staff(), h.Db, h.Client(Hospital()), h.Scope, new CurrentUser { Subject = "staff-1", Name = "Recepción Sintética", Role = "agent" });
    async Task AgentMoves(DateTimeOffset to)
    {
        await h.Say("patient", "Quiero cambiar mi cita");
        await h.Runtime(h.Model(AgentHarness.ToolCall("propose_action", new { action = "reschedule", appointmentId = appointment, doctorId = Doctor, startsAt = to, durationMinutes = 30 }), AgentHarness.Reply("Confirma, por favor.")), h.Sender(), Hospital()).Run(h.Job, CancellationToken.None);
        var proposal = Assert.Single(await h.Pending("proposal"));
        await h.Say("patient", "CONFIRMAR " + proposal.Code);
        await h.Runtime(new AgentHarness.Fake(_ => throw new InvalidOperationException("no model")), h.Sender(), Hospital()).Run(h.Job, CancellationToken.None);
    }
    [Theory]
    [InlineData("desk")]
    [InlineData("agent")]
    public async Task Move_from_desk_or_agent_is_not_notified(string who)
    {
        rows = [Row(s1)]; await Pass();

        if (who == "desk") await DeskMoves(s2); else await AgentMoves(s2);
        Assert.Equal(s2, (DateTimeOffset)rows.Single()["scheduledStart"]!); // Hospital applied it
        await Pass(); await Pass();

        Assert.Empty(await Notices()); Assert.Empty(sends);
        await using var read = h.NewContext();
        var baseline = await read.AppointmentBaselines.AsNoTracking().SingleAsync(b => b.AppointmentId == appointment);
        Assert.Equal((s2, (DateTimeOffset?)null), (baseline.StartsAt, baseline.ExpectedStartsAt));
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Sync_inside_hospitals_reschedule_handler_is_not_notified(bool seenBefore)
    {
        rows = [Row(s1)]; if (seenBefore) await Pass();
        await using var worker = h.NewContext();
        insideReschedule = () => Pass(service: Service(worker));

        await DeskMoves(s2);
        insideReschedule = null; await Pass();

        Assert.Empty(await Notices()); Assert.Empty(sends);
    }

    // ---------------- AVC-8 ----------------
    [Fact]
    public async Task Two_services_and_restarts_never_send_twice()
    {
        rows = [Row(s1, "cancelled-by-clinic", "to-call")];
        await using var a = h.NewContext(); await using var b = h.NewContext();

        await Task.WhenAll(Pass(service: Service(a)), Pass(service: Service(b)));
        await using var c = h.NewContext(); await Pass(service: Service(c)); // a restart: a new process, a new context

        Assert.Single(sends); Assert.Single(await Notices());
    }
    [Theory]
    [InlineData("S1 S2 S3 S2", 3)]
    [InlineData("S1 S2 S1 S2", 3)]
    [InlineData("S1 S2 S2 S2", 1)]
    public async Task Each_observed_move_is_told_once(string sequence, int told)
    {
        var at = new Dictionary<string, DateTimeOffset> { ["S1"] = s1, ["S2"] = s2, ["S3"] = s3 };
        foreach (var step in sequence.Split(' ')) { rows = [Row(at[step])]; await Pass(); }
        Assert.Equal(told, sends.Count);
        Assert.Equal(told, (await Notices()).Select(n => n.BaselineVersion).Distinct().Count());
        Assert.Equal(Expected(at[sequence.Split(' ')[^1]]), sends[^1].Parameters); // the patient's last word is the start Hospital shows
    }
    [Fact]
    public async Task The_index_refuses_a_second_notice_for_the_same_fact()
    {
        var row = new AppointmentNotice { TenantId = h.Scope.Id, ContactId = h.Contact.Id, PatientId = h.Contact.PatientId!.Value, ChannelId = h.Conversation.ChannelId, AppointmentId = appointment, Kind = "moved", BaselineVersion = 3, PreviousStartsAt = s1, StartsAt = s2 };
        h.Db.AppointmentNotices.Add(row); await h.Db.SaveChangesAsync();
        await using var other = h.NewContext();
        other.AppointmentNotices.Add(new AppointmentNotice { TenantId = h.Scope.Id, ContactId = h.Contact.Id, PatientId = row.PatientId, ChannelId = row.ChannelId, AppointmentId = appointment, Kind = "moved", BaselineVersion = 3, PreviousStartsAt = s1, StartsAt = s3 });
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => other.SaveChangesAsync());
        Assert.Equal("23505", Assert.IsType<Npgsql.PostgresException>(error.InnerException).SqlState);
    }

    // ---------------- AVC-9 ----------------
    [Theory]
    [InlineData("back to booked")]
    [InlineData("moved again")]
    [InlineData("desk notified")]
    [InlineData("start passed")]
    public async Task Reread_before_send_cancels_a_stale_notice(string change)
    {
        rows = [Row(s1)]; await Pass();
        var service = Service();
        rows = change == "back to booked" || change == "desk notified" ? [Row(s1, "cancelled-by-clinic", "to-call")] : [Row(s2)];
        await service.Sync(DateTimeOffset.UtcNow);
        var pending = Assert.Single(await Notices(), n => n.Status == "pending");
        rows = change switch { "back to booked" => [Row(s1)], "desk notified" => [Row(s1, "cancelled-by-clinic", "notified")], "moved again" => [Row(s3)], _ => rows };

        await service.DispatchNotice(pending.Id, change == "start passed" ? pending.StartsAt.AddMinutes(1) : DateTimeOffset.UtcNow);

        var after = (await Notices()).Single(n => n.Id == pending.Id);
        Assert.Equal(change == "start passed" ? "skipped" : "cancelled", after.Status);
        Assert.NotNull(after.Reason);
        Assert.Empty(sends);
    }

    // ---------------- AVC-10 ----------------
    async Task Delivery(string messageExternalId, string status)
    {
        const string secret = "synthetic-webhook-secret";
        var channel = await h.Db.Channels.AsNoTracking().SingleAsync(c => c.Id == h.Conversation.ChannelId);
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            phone_number_id = channel.PhoneNumberId,
            conversation = new { id = "conv-synthetic", phone_number = h.Contact.Phone },
            message = new { id = messageExternalId, to = h.Contact.Phone, timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), type = "template", kapso = new { direction = "outbound", status } },
        });
        var ctx = new DefaultHttpContext(); ctx.Request.Body = new MemoryStream(body); ctx.Request.ContentLength = body.Length;
        ctx.Request.Headers["X-Webhook-Signature"] = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body)).ToLowerInvariant();
        ctx.Request.Headers["X-Webhook-Event"] = "whatsapp.message." + status; ctx.Request.Headers["X-Idempotency-Key"] = Guid.NewGuid().ToString();
        await using var webhook = h.NewContext();
        await WhatsAppEndpoints.Receive(ctx, webhook, h.Scope, h.Config(new() { ["KAPSO_WEBHOOK_SECRET"] = secret, ["PHONE_HASH_KEY"] = "synthetic-phone-hash-key" }), Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
    }
    async Task<string> SentNoticeExternalId() { await using var read = h.NewContext(); var n = (await read.AppointmentNotices.AsNoTracking().SingleAsync()).MessageId; return (await read.Messages.AsNoTracking().SingleAsync(m => m.Id == n)).ExternalId!; }
    [Theory]
    [InlineData("delivered", 1)]
    [InlineData("read", 1)]
    [InlineData("failed", 0)]
    [InlineData("sent", 0)]
    public async Task Delivered_notice_records_notified_once_with_the_service_account(string status, int recorded)
    {
        rows = [Row(s1, "cancelled-by-clinic", "to-call")]; await Pass();
        await Delivery(await SentNoticeExternalId(), status);

        await Pass(); await Pass(); await Pass();

        Assert.Equal(recorded, notices.Count);
        if (recorded == 1) { Assert.StartsWith($"/v1/agenda/{appointment}/notice {{\"state\":\"notified\"}} ", notices[0]); Assert.EndsWith(".synthetic", notices[0]); } // the service account's token
    }
    /// <summary>R-5 (D5 ronda 2): a notice whose «notified» cannot be saved stays out of the context, so the pass still saves its own state and
    /// says the notices failed, instead of failing the whole sync on that same row again.</summary>
    [Fact]
    public async Task A_notice_that_cannot_be_saved_never_fails_the_rest_of_the_sync()
    {
        rows = [Row(s1, "cancelled-by-clinic", "to-call")]; await Pass();
        await Delivery(await SentNoticeExternalId(), "delivered");

        await using (var failing = h.With(new FailsOnce("\"HospitalNoticeAt\" = ", once: false))) await Service(failing).Sync(DateTimeOffset.UtcNow);

        await using var read = h.NewContext();
        Assert.Equal("No se pudieron revisar los avisos de 1 contacto(s). Se volverá a intentar.", (await read.Tenants.AsNoTracking().SingleAsync(t => t.Id == h.Scope.Id)).ReminderSyncError);
        Assert.Null((await read.AppointmentNotices.AsNoTracking().SingleAsync()).HospitalNoticeAt);
    }
    [Fact]
    public async Task Nothing_is_recorded_once_hospital_no_longer_shows_it_to_call_and_a_refusal_is_noted_once()
    {
        rows = [Row(s1, "cancelled-by-clinic", "to-call")]; await Pass();
        await Delivery(await SentNoticeExternalId(), "delivered");
        hospitalAnswer = r => r.RequestUri!.AbsolutePath.EndsWith("/notice") ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"code\":\"scheduling.notice_requires_clinic_cancellation\"}") } : null;
        await Pass(); await Pass();
        var notice = Assert.Single(await Notices());
        Assert.NotNull(notice.HospitalNoticeAt); Assert.Contains("no registró", notice.Reason);
        hospitalAnswer = null; await Pass();
        Assert.Empty(notices); // the refusal is not sent again
        rows = [Row(s1, "cancelled-by-clinic", "notified")]; await Pass();
        Assert.Empty(notices);
    }
    [Fact]
    public async Task A_persons_sync_never_records_the_notice()
    {
        rows = [Row(s1, "cancelled-by-clinic", "to-call")]; await Pass();
        await Delivery(await SentNoticeExternalId(), "delivered");
        var token = "e30." + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { tenant_id = h.Scope.Id, exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds() })).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".person";

        await Service().AsUser(token).SyncAsPerson(DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Empty(notices);
    }

    // ---------------- AVC-11 ----------------
    [Theory]
    [InlineData("no consent")]
    [InlineData("channel off")]
    [InlineData("reminders off")]
    [InlineData("send gate off")]
    [InlineData("switch off")]
    [InlineData("general number")]
    public async Task Nothing_without_consent_channel_switches_or_in_reminders_mode(string condition)
    {
        rows = [Row(s1, "cancelled-by-clinic", "to-call")];
        var tenant = await h.Db.Tenants.SingleAsync(t => t.Id == h.Scope.Id); var channel = await h.Db.Channels.SingleAsync(c => c.Id == h.Conversation.ChannelId);
        switch (condition)
        {
            case "no consent": h.Contact.ReminderConsentAt = null; break;
            case "channel off": channel.Enabled = false; break;
            case "reminders off": tenant.RemindersEnabled = false; break;
            case "switch off": tenant.ChangeNoticesEnabled = false; break;
            case "general number": tenant.Mode = "reminders"; break;
        }
        await h.Db.SaveChangesAsync();
        var service = Service(config: condition == "send gate off" ? new() : On);

        // A disabled reminder channel stops the pass itself; a general-number hospital syncs Hospital's other list, which this double does not serve.
        try { await service.Sync(DateTimeOffset.UtcNow); } catch (Exception ex) when (ex is ArgumentException || condition == "general number") { }
        await using (var read = h.NewContext()) foreach (var id in await read.AppointmentNotices.Select(n => n.Id).ToListAsync()) await service.DispatchNotice(id, DateTimeOffset.UtcNow);

        Assert.Empty(sends);
        Assert.DoesNotContain(await Notices(), n => n.Status is "pending" or "sent" or "sending");
    }

    // ---------------- AVC-12 ----------------
    [Fact]
    public async Task One_read_per_contact_to_today_plus_30_and_reminders_only_for_two_days()
    {
        var now = DateTimeOffset.UtcNow; var today = HospitalClient.ClinicalDay(now, "America/El_Salvador");
        var near = Hour(1, 18); var far = Hour(20, 15);
        rows = [Row(near, id: Guid.NewGuid()), Row(far), Row(now.AddMinutes(10), "cancelled-by-clinic", "to-call", Guid.NewGuid())];

        await Service().Sync(now);

        Assert.Equal([$"?from={today:yyyy-MM-dd}&to={today.AddDays(30):yyyy-MM-dd}"], reads);
        await using var read = h.NewContext();
        Assert.Equal([near, near], await read.AppointmentReminders.AsNoTracking().Select(r => r.StartsAt).ToListAsync());
        var skipped = Assert.Single(await Notices()); // within 15 minutes: visible to the desk, never sent
        Assert.Equal(("skipped", "La cita ya pasó o empieza en menos de 15 minutos."), (skipped.Status, skipped.Reason));
    }

    // ---------------- AVC-13 ----------------
    [Fact]
    public async Task A_template_not_yet_approved_keeps_the_notice_pending_without_another_text()
    {
        rows = [Row(s1, "cancelled-by-clinic", "to-call")]; templateStatus = "PENDING";
        await Pass();
        var notice = Assert.Single(await Notices());
        Assert.Equal(("pending", "Plantilla pendiente de aprobación."), (notice.Status, notice.Reason));
        Assert.Empty(sends);
        templateStatus = "APPROVED"; await Pass();
        Assert.Single(sends);
    }

    [Fact]
    public async Task The_switch_is_the_administrators_audited_and_off_by_default()
    {
        await using (var fresh = h.NewContext()) Assert.False(new Tenant().ChangeNoticesEnabled);
        var settings = h.Config(On); var kapso = new KapsoClient(new HttpClient(Kapso()), settings); var locks = new ConversationService(h.Db, h.Scope, kapso);
        var channel = h.Conversation.ChannelId; var reception = new CurrentUser { Subject = "rec-1", Role = "reception", Name = "Recepción" };
        await Assert.ThrowsAsync<AccessDeniedException>(() => ReminderEndpoints.Configure(new(true, channel, ChangeNoticesEnabled: false), h.Db, reception, h.Scope, locks, kapso));
        var admin = new CurrentUser { Subject = "admin-1", Role = "admin", Name = "Administración" };

        await ReminderEndpoints.Configure(new(true, channel, ChangeNoticesEnabled: false), h.Db, admin, h.Scope, locks, kapso);

        await using var read = h.NewContext();
        Assert.False((await read.Tenants.AsNoTracking().SingleAsync(t => t.Id == h.Scope.Id)).ChangeNoticesEnabled);
        Assert.Equal(["disabled"], await read.Audits.Where(a => a.Action == "appointment_notices.configured" && a.Actor == "admin-1").Select(a => a.Resource).ToListAsync());
    }
    [Fact]
    public async Task The_administrator_sees_both_notice_templates_and_the_queue_with_reasons()
    {
        rows = [Row(s1, "cancelled-by-clinic", "to-call")]; templateStatus = "PENDING"; await Pass();
        var admin = new CurrentUser { Subject = "admin-1", Role = "admin", Name = "Administración" };
        var settings = h.Config(On); var kapso = new KapsoClient(new HttpClient(Kapso()), settings);

        var templates = JsonSerializer.SerializeToElement(((IValueHttpResult)await ReminderEndpoints.Templates(h.Db, admin, h.Scope, kapso, CancellationToken.None)).Value).EnumerateArray()
            .Where(t => t.TryGetProperty("notice", out _)).Select(t => (t.GetProperty("name").GetString(), t.GetProperty("status").GetString(), t.GetProperty("ready").GetBoolean())).ToList();
        var overview = JsonSerializer.SerializeToElement(((IValueHttpResult)await ReminderEndpoints.Overview(h.Db, admin, h.Scope, settings)).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)); // as the API writes it

        Assert.Equal([(TemplateCatalog.Cancelada.Name, "PENDING", false), (TemplateCatalog.Movida.Name, "PENDING", false)], templates);
        Assert.True(overview.GetProperty("changeNoticesEnabled").GetBoolean());
        var notice = Assert.Single(overview.GetProperty("notices").EnumerateArray());
        Assert.Equal(("cancelled", "pending", "Plantilla pendiente de aprobación.", "Paciente Sintético"), (notice.GetProperty("kind").GetString(), notice.GetProperty("status").GetString(), notice.GetProperty("reason").GetString(), notice.GetProperty("patientName").GetString()));
    }

    // ---------------- AVC-14 ----------------
    [Theory]
    [InlineData("400", "failed")]
    [InlineData("401", "failed")]
    [InlineData("429", "failed")]
    [InlineData("500", "uncertain")]
    [InlineData("no id", "uncertain")]
    public async Task Kapso_failures_are_failed_or_uncertain_and_never_retried(string answer, string status)
    {
        rows = [Row(s1, "cancelled-by-clinic", "to-call")];
        sendAnswer = () => answer == "no id" ? AgentHarness.Json(new { messaging_product = "whatsapp" }) : new HttpResponseMessage((HttpStatusCode)int.Parse(answer, CultureInfo.InvariantCulture)) { Content = new StringContent("{}") };

        await Pass(); await Pass(); await Pass();

        Assert.Single(sends);
        Assert.Equal(status, Assert.Single(await Notices()).Status);
        await using var read = h.NewContext();
        Assert.True(await read.Activities.AnyAsync(a => a.Kind == "delivery" && a.ConversationId == h.Conversation.Id));
        // The patient may not know the appointment changed: the conversation surfaces in the inbox, open and high (review of round 1).
        var conversation = await read.Conversations.AsNoTracking().SingleAsync(c => c.Id == h.Conversation.Id);
        Assert.Equal(("open", "high"), (conversation.State, conversation.Priority));
    }
    [Theory]
    [InlineData(500)]
    [InlineData(404)]
    public async Task Hospital_failing_on_the_reread_leaves_it_pending_and_reads_again(int code)
    {
        rows = [Row(s1, "cancelled-by-clinic", "to-call")];
        var service = Service(); await service.Sync(DateTimeOffset.UtcNow);
        var pending = Assert.Single(await Notices());
        hospitalAnswer = r => r.RequestUri!.AbsolutePath.StartsWith("/v1/agenda/patients/") ? new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent("{}") } : null;

        await Assert.ThrowsAsync<HospitalIntegrationException>(() => service.DispatchNotice(pending.Id, DateTimeOffset.UtcNow));
        Assert.Equal("pending", (await Notices()).Single().Status);
        hospitalAnswer = null; await Service().DispatchNotice(pending.Id, DateTimeOffset.UtcNow);

        Assert.Single(sends);
        Assert.Equal("sent", (await Notices()).Single().Status);
    }

    // ---------------- Review of round 1 (minors) ----------------
    /// <summary>A service account Hospital does not accept (badly provisioned, a token it rejects) is not «the appointment is no longer to call»:
    /// nothing is marked as recorded, the reason says what happened, and the next pass records it once Hospital accepts.</summary>
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_service_account_hospital_refuses_is_retried_and_never_noted_as_no_longer_to_call(HttpStatusCode code)
    {
        rows = [Row(s1, "cancelled-by-clinic", "to-call")]; await Pass();
        await Delivery(await SentNoticeExternalId(), "delivered");
        hospitalAnswer = r => r.RequestUri!.AbsolutePath.EndsWith("/notice") ? new HttpResponseMessage(code) : null;
        await Pass();
        var notice = Assert.Single(await Notices());
        Assert.Null(notice.HospitalNoticeAt);
        Assert.Equal("Hospital no aceptó la cuenta de servicio de Recepción al registrar el aviso; se reintentará.", notice.Reason);

        hospitalAnswer = null; await Pass();

        Assert.Single(notices);
        Assert.NotNull(Assert.Single(await Notices()).HospitalNoticeAt);
    }

    /// <summary>No baseline yet; a pass adopts Recepción's provisional row while Hospital is asked, and Hospital then refuses the move for good.
    /// The expectation goes with the refusal: when the clinic later moves the appointment to exactly that start, the patient is told.</summary>
    [Fact]
    public async Task A_refused_move_leaves_no_expectation_even_after_a_pass_adopted_the_provisional_row()
    {
        rows = [Row(s1)];
        await using var worker = h.NewContext();

        await Assert.ThrowsAsync<HospitalIntegrationException>(() => AppointmentNotices.RescheduleFromRecepcion(h.Db, h.Scope, appointment, s2, async () =>
        { await Pass(service: Service(worker)); throw new HospitalIntegrationException("hospital.http_409", HttpStatusCode.Conflict); }));

        await using (var read = h.NewContext()) Assert.Null((await read.AppointmentBaselines.AsNoTracking().SingleAsync(b => b.AppointmentId == appointment)).ExpectedStartsAt);
        rows = [Row(s2)]; await Pass();
        Assert.Equal(TemplateCatalog.Movida.Name, Assert.Single(sends).Name);
    }

    /// <summary>While the templates wait for Meta, a pass with several pending notices lists the WABA's templates once, not once per notice.</summary>
    [Fact]
    public async Task One_template_listing_per_pass_whatever_the_number_of_pending_notices()
    {
        rows = [Row(s1, "cancelled-by-clinic", "to-call"), Row(s2, "cancelled-by-clinic", "to-call", Guid.NewGuid()), Row(s3, "cancelled-by-clinic", "to-call", Guid.NewGuid())];
        templateStatus = "PENDING";

        await Pass();

        Assert.Equal(3, (await Notices()).Count(n => n.Status == "pending"));
        Assert.Equal(1, templateReads);
    }

    /// <summary>AVC-11 «BAJA» through the real webhook (as RCT-6): a notice already pending is withdrawn with the consent, and nothing goes out.</summary>
    [Fact]
    public async Task BAJA_through_the_webhook_withdraws_a_pending_notice()
    {
        rows = [Row(s1, "cancelled-by-clinic", "to-call")]; templateStatus = "PENDING";
        await Pass();
        Assert.Equal("pending", Assert.Single(await Notices()).Status);

        await h.Webhook("BAJA");
        templateStatus = "APPROVED"; await Pass();

        await using (var read = h.NewContext()) Assert.Null((await read.Contacts.AsNoTracking().SingleAsync(c => c.Id == h.Contact.Id)).ReminderConsentAt);
        Assert.Empty(sends);
        Assert.Equal("cancelled", Assert.Single(await Notices()).Status);
    }
}
