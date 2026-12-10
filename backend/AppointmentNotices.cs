using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Recepcion.Integrations;
namespace Recepcion;

/// <summary>D5 · AVC (docs/aviso-de-cambio-de-cita.md, plan §D-5…D-7): the clinic cancelled or moved a patient's appointment, so the patient is told
/// once by template. The facts come from the reminders' own read of Hospital (one per contact and pass); the baseline is the last start Recepción
/// saw, and a move Recepción itself asked for is never announced (INV-AVC-3).</summary>
public static class AppointmentNotices
{
    /// <summary>A baseline created by <see cref="RescheduleFromRecepcion"/> before any start was observed: Sync adopts it as a first sight.
    /// ponytail: a sentinel version instead of a column; one the day something else needs to tell «provisional» apart.</summary>
    public const int Provisional = -1;
    /// <summary>Hospital's codes for «nothing was applied» (definitive 4xx); anything else may have been applied.</summary>
    static bool Definitive(Exception ex) => ex is HospitalIntegrationException { StatusCode: >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError and not HttpStatusCode.RequestTimeout } h && h.Code != "hospital.timeout";

    /// <summary>D-6: the one way Recepción moves an appointment (desk and agent). The expected start is saved and committed before Hospital is
    /// called, so a Sync that sees the new start in between adopts it without a notice; after Hospital answers, the baseline follows.</summary>
    public static async Task RescheduleFromRecepcion(CrmDb db, TenantScope scope, Guid appointmentId, DateTimeOffset start, Func<Task> reschedule, CancellationToken ct = default)
    {
        start = ReminderRules.Instant(start.ToUniversalTime()); var now = DateTimeOffset.UtcNow;
        var row = await db.AppointmentBaselines.AsNoTracking().SingleOrDefaultAsync(x => x.AppointmentId == appointmentId, ct);
        if (row is null)
        {
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO ""AppointmentBaselines"" (""Id"",""TenantId"",""AppointmentId"",""StartsAt"",""Version"",""ExpectedStartsAt"",""UpdatedAt"")
                VALUES ({Guid.NewGuid()},{scope.Id},{appointmentId},{start},{Provisional},{start},{now}) ON CONFLICT (""TenantId"",""AppointmentId"") DO NOTHING", ct);
            row = await db.AppointmentBaselines.AsNoTracking().SingleAsync(x => x.AppointmentId == appointmentId, ct);
            if (inserted == 0) await db.AppointmentBaselines.Where(x => x.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpectedStartsAt, start).SetProperty(x => x.UpdatedAt, now), ct);
        }
        else await db.AppointmentBaselines.Where(x => x.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpectedStartsAt, start).SetProperty(x => x.UpdatedAt, now), ct);
        var version = row.Version;
        try { await reschedule(); }
        catch (Exception ex)
        {
            // Nothing was applied: the expectation goes. In doubt it stays, and Sync adopts the start if Hospital did apply it. A provisional row
            // in either case goes too: the next Sync takes the start Hospital shows as a first sight, whichever it is.
            // A Sync may have adopted the provisional row meanwhile (it is version 0 now): a definitive refusal still takes the expectation away,
            // or a later move by the clinic to exactly that start would be adopted silently.
            var deleted = version == Provisional ? await db.AppointmentBaselines.Where(x => x.Id == row.Id && x.Version == Provisional).ExecuteDeleteAsync(CancellationToken.None) : 0;
            if (deleted == 0 && Definitive(ex)) await db.AppointmentBaselines.Where(x => x.Id == row.Id && x.ExpectedStartsAt == start).ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpectedStartsAt, (DateTimeOffset?)null), CancellationToken.None);
            throw;
        }
        // Applied. A Sync that already adopted it changed the version, and then nothing is left to do here.
        if (version == Provisional)
            await db.AppointmentBaselines.Where(x => x.Id == row.Id && x.Version == Provisional).ExecuteUpdateAsync(s => s.SetProperty(x => x.Version, 0).SetProperty(x => x.StartsAt, start).SetProperty(x => x.ExpectedStartsAt, (DateTimeOffset?)null).SetProperty(x => x.UpdatedAt, now), CancellationToken.None);
        else
            await db.AppointmentBaselines.Where(x => x.Id == row.Id && x.Version == version && x.ExpectedStartsAt == start).ExecuteUpdateAsync(s => s.SetProperty(x => x.StartsAt, start).SetProperty(x => x.Version, version + 1).SetProperty(x => x.ExpectedStartsAt, (DateTimeOffset?)null).SetProperty(x => x.UpdatedAt, now), CancellationToken.None);
    }

    /// <summary>The worker may tell patients: the administrator's switch, the installation's send gate and the reminders' own switch (INV-AVC-6).</summary>
    public static bool Active(Tenant tenant, IConfiguration config) => tenant.Mode != "reminders" && tenant.ChangeNoticesEnabled && tenant.RemindersEnabled && config["REMINDERS_SEND_ENABLED"] == "true";
    public static CatalogEntry Template(string kind) => kind == "cancelled" ? TemplateCatalog.Cancelada : TemplateCatalog.Movida;
    public static string Note(string kind, DateTimeOffset start, string zone)
    {
        var (date, time) = ReminderRules.Local(start, zone);
        return kind == "cancelled" ? $"Aviso automático: la clínica canceló la cita del {date[..5]} a las {time}." : $"Aviso automático: la clínica movió la cita al {date[..5]} a las {time}.";
    }
}

public sealed partial class AppointmentReminderService
{
    /// <summary>Set by <see cref="AsUser"/>: a person's sync never records anything in Hospital in their name (INV-HD5-2, plan §D-5 c).</summary>
    public bool Person { get; init; }
    /// <summary>The templates Kapso listed for each number during this pass (the service lives for one tenant's pass).</summary>
    readonly Dictionary<string, IReadOnlyList<JsonElement>> listedTemplates = [];

    /// <summary>§D-5 (b) and (c), for one contact, from the rows of the same read the reminders used. The baseline is read now, after Hospital,
    /// without the context's cache (§D-6). Notices are written with ON CONFLICT DO NOTHING: the unique index is what forbids a second one.</summary>
    async Task Observe(Tenant tenant, Contact contact, Guid channelId, JsonElement[] rows, DateTimeOffset now, CancellationToken ct)
    {
        now = now.ToUniversalTime();
        var active = AppointmentNotices.Active(tenant, config);
        var ids = rows.Select(a => a.GetProperty("appointmentId").GetGuid()).ToArray();
        var baselines = await db.AppointmentBaselines.AsNoTracking().Where(b => ids.Contains(b.AppointmentId)).ToDictionaryAsync(b => b.AppointmentId, ct);
        async Task Notice(Guid appointment, string kind, int version, DateTimeOffset previous, DateTimeOffset start)
        {
            // AVC-12: past or within 15 minutes, the desk sees it skipped with its reason; nothing goes out.
            var late = start <= now.AddMinutes(15);
            await db.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO ""AppointmentNotices"" (""Id"",""TenantId"",""ContactId"",""PatientId"",""ChannelId"",""AppointmentId"",""Kind"",""BaselineVersion"",""PreviousStartsAt"",""StartsAt"",""Status"",""Reason"",""CreatedAt"")
                VALUES ({Guid.NewGuid()},{scope.Id},{contact.Id},{contact.PatientId!.Value},{channelId},{appointment},{kind},{Math.Max(version, 0)},{previous},{start},{(late ? "skipped" : "pending")},NULLIF({(late ? "La cita ya pasó o empieza en menos de 15 minutos." : "")},''),{now})
                ON CONFLICT (""TenantId"",""AppointmentId"",""Kind"",""BaselineVersion"") DO NOTHING", ct);
        }
        foreach (var a in rows)
        {
            var id = a.GetProperty("appointmentId").GetGuid(); var start = ReminderRules.Instant(a.GetProperty("scheduledStart").GetDateTimeOffset());
            var status = a.GetProperty("status").GetString(); var baseline = baselines.GetValueOrDefault(id);
            // A cancellation by the clinic is told the first time it is seen: Hospital's «to-call» decides, not a baseline (AVC-7, INV-AVC-2).
            if (status == "cancelled-by-clinic" && WhatsAppEndpoints.Get(a, "noticeState") == "to-call" && active && start > now)
                await Notice(id, "cancelled", baseline?.Version ?? 0, start, start);
            if (!ReminderRules.Booked(status)) continue;
            if (baseline is null)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO ""AppointmentBaselines"" (""Id"",""TenantId"",""AppointmentId"",""StartsAt"",""Version"",""UpdatedAt"")
                    VALUES ({Guid.NewGuid()},{scope.Id},{id},{start},{0},{now}) ON CONFLICT (""TenantId"",""AppointmentId"") DO NOTHING", ct);
                continue;
            }
            if (baseline.Version == AppointmentNotices.Provisional)
            {
                // Recepción asked for a move and has not seen it confirmed: whatever Hospital shows now is a first sight.
                await db.AppointmentBaselines.Where(b => b.Id == baseline.Id && b.Version == AppointmentNotices.Provisional).ExecuteUpdateAsync(s => s.SetProperty(b => b.StartsAt, start).SetProperty(b => b.Version, 0)
                    .SetProperty(b => b.ExpectedStartsAt, baseline.ExpectedStartsAt == start ? null : baseline.ExpectedStartsAt).SetProperty(b => b.UpdatedAt, now), ct);
                continue;
            }
            if (baseline.StartsAt == start)
            {
                if (baseline.ExpectedStartsAt == start) await db.AppointmentBaselines.Where(b => b.Id == baseline.Id && b.ExpectedStartsAt == start).ExecuteUpdateAsync(s => s.SetProperty(b => b.ExpectedStartsAt, (DateTimeOffset?)null), ct);
                continue;
            }
            // A new start. Recepción's own (INV-AVC-3) is adopted silently; any other is one move, told once, under the version it was seen at.
            var ours = baseline.ExpectedStartsAt == start;
            // INV-AVC-1: the new baseline and its notice commit together; a failure in between leaves the old start, and the next pass tells it.
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var adopted = await db.AppointmentBaselines.Where(b => b.Id == baseline.Id && b.Version == baseline.Version).ExecuteUpdateAsync(s => s.SetProperty(b => b.StartsAt, start).SetProperty(b => b.Version, baseline.Version + 1)
                .SetProperty(b => b.ExpectedStartsAt, ours ? null : baseline.ExpectedStartsAt).SetProperty(b => b.UpdatedAt, now), ct);
            if (adopted == 1 && !ours && active && start > now) await Notice(id, "moved", baseline.Version, baseline.StartsAt, start);
            await tx.CommitAsync(ct);
        }
        if (!Person) await RecordDelivered(contact, rows, ct);
    }

    /// <summary>AVC-10 (A-9): a cancellation notice WhatsApp reports delivered or read is recorded in Hospital as «notified», once, with the service
    /// account, and only while the same read still shows it to call. A failed or doubtful send records nothing: the desk keeps calling.</summary>
    async Task RecordDelivered(Contact contact, JsonElement[] rows, CancellationToken ct)
    {
        var toCall = rows.Where(a => a.GetProperty("status").GetString() == "cancelled-by-clinic" && WhatsAppEndpoints.Get(a, "noticeState") == "to-call")
            .Select(a => a.GetProperty("appointmentId").GetGuid()).ToHashSet();
        if (toCall.Count == 0) return;
        var delivered = await db.AppointmentNotices.Where(n => n.ContactId == contact.Id && n.Kind == "cancelled" && n.Status == "sent" && n.HospitalNoticeAt == null && toCall.Contains(n.AppointmentId)
            && db.Messages.Any(m => m.Id == n.MessageId && (m.Status == "delivered" || m.Status == "read"))).ToListAsync(ct);
        foreach (var notice in delivered)
        {
            try { await hospital.RecordNoticeAsync(scope.Id, notice.AppointmentId, ct); notice.HospitalNoticeAt = DateTimeOffset.UtcNow; notice.Reason = "Hospital registró que el paciente fue avisado."; }
            // The service account itself refused (not provisioned, a token Hospital rejects): nothing about the appointment; said, and retried next pass.
            catch (HospitalIntegrationException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            { notice.Reason = "Hospital no aceptó la cuenta de servicio de Recepción al registrar el aviso; se reintentará."; }
            // Refused for good (the appointment is no longer to call): noted, never sent again. In doubt, the next pass reads Hospital again first.
            catch (HospitalIntegrationException ex) when (ex.StatusCode is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError and not HttpStatusCode.RequestTimeout && ex.Code != "hospital.timeout")
            { notice.HospitalNoticeAt = DateTimeOffset.UtcNow; notice.Reason = "Hospital no registró el aviso: la cita ya no estaba por avisar."; }
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>§D-7: one notice, under the reminders' lock, as <see cref="Dispatch"/> sends a reminder: the conditions of AVC-11, Hospital read again
    /// on the start's day (AVC-9), the template approved now (AVC-13), and the message, activity and attempt saved before Kapso. Never retried.</summary>
    public async Task DispatchNotice(Guid id, DateTimeOffset now, CancellationToken ct = default)
    {
        using var lease = await conversations.Lock(ReminderRules.LockId(scope.Id), ct);
        var row = await db.AppointmentNotices.SingleOrDefaultAsync(n => n.Id == id, ct); if (row is null) return;
        await db.Entry(row).ReloadAsync(ct); if (row.Status != "pending") return;
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == scope.Id, ct);
        if (!AppointmentNotices.Active(tenant, config)) return;
        async Task Stop(string status, string reason) { row.Status = status; row.Reason = reason; await db.SaveChangesAsync(ct); }
        if (row.StartsAt <= now.AddMinutes(15)) { await Stop("skipped", "La cita ya pasó o empieza en menos de 15 minutos."); return; }
        var contact = await db.Contacts.AsNoTracking().SingleOrDefaultAsync(c => c.Id == row.ContactId, ct);
        var channel = await db.Channels.AsNoTracking().SingleOrDefaultAsync(c => c.Id == row.ChannelId, ct);
        if (contact?.PatientId != row.PatientId || contact.ReminderConsentAt is null || channel is null || !channel.Enabled || tenant.ReminderChannelId != row.ChannelId)
        { await Stop("cancelled", "Autorización, paciente o canal ya no disponibles."); return; }
        // INV-AVC-5: Hospital is read again right before; an error leaves it pending and the next pass reads again (never sends again).
        var day = HospitalClient.ClinicalDay(row.StartsAt, tenant.TimeZone);
        var agenda = await hospital.GetPatientAppointmentRangeAsync(scope.Id, row.PatientId, contact.Phone, day, day, ct);
        var current = agenda.GetProperty("rows").EnumerateArray().Where(a => a.GetProperty("appointmentId").GetGuid() == row.AppointmentId
            && ReminderRules.Instant(a.GetProperty("scheduledStart").GetDateTimeOffset()) == row.StartsAt).ToArray();
        var still = row.Kind == "cancelled"
            ? current.Any(a => a.GetProperty("status").GetString() == "cancelled-by-clinic" && WhatsAppEndpoints.Get(a, "noticeState") == "to-call")
            : current.Any(a => ReminderRules.Booked(a.GetProperty("status").GetString()));
        if (!still) { await Stop("cancelled", row.Kind == "cancelled" ? "La cita ya no está por avisar en Hospital." : "La cita cambió otra vez o ya no está programada en Hospital."); return; }
        var entry = AppointmentNotices.Template(row.Kind);
        // One listing per number and pass: with 500 hospitals waiting for Meta (OQ-D5-1), one read per pending notice a minute adds up.
        if (!listedTemplates.TryGetValue(channel.PhoneNumberId, out var listed)) listedTemplates[channel.PhoneNumberId] = listed = await kapso.Templates(channel.PhoneNumberId, ct);
        var template = KapsoClient.Find(listed, entry, tenant.ReminderLanguage);
        if (!KapsoClient.CatalogTemplate(template, entry)) { row.Reason = "Plantilla pendiente de aprobación."; await db.SaveChangesAsync(ct); return; }
        var conv = await db.Conversations.SingleOrDefaultAsync(c => c.ContactId == contact.Id && c.ChannelId == channel.Id, ct);
        if (conv is null) { conv = new() { TenantId = scope.Id, ContactId = contact.Id, ChannelId = channel.Id, Status = "human" }; db.Add(conv); await db.SaveChangesAsync(ct); }
        using var conversationLease = await conversations.Lock(conv.Id, ct);
        await db.Entry(conv).ReloadAsync(ct);
        var (date, time) = ReminderRules.Local(row.StartsAt, tenant.TimeZone);
        var values = new Dictionary<string, string> { ["hospital"] = tenant.Name, ["fecha"] = date, ["hora"] = time };
        var body = KapsoClient.Preview(template, entry, values);
        var message = new Message { TenantId = scope.Id, ConversationId = conv.Id, Sender = "system", Type = "template", Body = body, Status = "sending", RequestKey = "notice:" + row.Id, MediaName = ConversationService.TemplateRequest(entry.Name, row.AppointmentId) };
        db.Add(message); row.MessageId = message.Id; row.Status = "sending"; row.AttemptedAt = now; row.Reason = null;
        db.Activities.Add(new() { TenantId = scope.Id, ContactId = contact.Id, ConversationId = conv.Id, MessageId = message.Id, Actor = "Avisos", ActorRole = "system", Kind = "appointment_notice", Body = AppointmentNotices.Note(row.Kind, row.StartsAt, tenant.TimeZone) });
        await db.SaveChangesAsync(ct); // durable attempt before external I/O, never replayed
        try
        {
            message.ExternalId = (await kapso.SendTemplate(channel.PhoneNumberId, contact.Phone, entry.Name, tenant.ReminderLanguage, entry.Parameters.Select(p => (p, values[p])).ToList(), ct)).Id;
            message.Status = "sent"; row.Status = "sent";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ArgumentException)
        {
            var refused = ex is HttpRequestException { StatusCode: >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError };
            message.Status = refused || ex is ArgumentException ? "failed" : "uncertain"; row.Status = message.Status;
            row.Reason = refused ? "WhatsApp rechazó el envío; no se entregó. Avise al paciente por otra vía." : "Entrega sin confirmar. Revise WhatsApp antes de avisar de nuevo.";
            db.Activities.Add(new() { TenantId = scope.Id, ContactId = contact.Id, ConversationId = conv.Id, MessageId = message.Id, Actor = "Avisos", ActorRole = "system", Kind = "delivery", Body = row.Reason });
            // The patient may not know their appointment changed: the conversation comes up in the inbox for someone to tell them another way.
            InboxWorkflow.SetState(conv, "open"); if (conv.Priority is "low" or "normal") conv.Priority = "high";
        }
        conv.LastMessage = body.Length > 160 ? body[..160] : body; conv.UpdatedAt = now; conv.Revision++;
        await db.SaveChangesAsync(CancellationToken.None);
    }
}
