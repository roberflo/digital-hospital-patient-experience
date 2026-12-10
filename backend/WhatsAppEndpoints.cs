using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Recepcion.Integrations;
namespace Recepcion;

public static class WhatsAppEndpoints
{
    /// <summary>A reply typed by the staff, from the CRM or /inbox: pauses the agent, leaves the Activity and is idempotent by the client's key.</summary>
    public static async Task<IResult> SendMessage(Guid id, SendInput b, HttpContext ctx, CrmDb db, TenantScope t, CurrentUser u, ConversationService svc)
    {
        var body = Rules.Required(b.Body, 4000); var key = ctx.Request.Headers["Idempotency-Key"].ToString(); ConversationService.RequireKey(key);
        var conv = await db.Conversations.SingleOrDefaultAsync(x => x.Id == id); if (conv is null) return Results.NotFound();
        // A refused send must not pause the agent or reassign the conversation (INV-5). RB-1: a replayed key is not a send: it answers the
        // original and changes nothing, whoever repeats it. The conversation stays locked (re-entrant) until Send has stored the message, so a
        // replay in flight sees the first; the team lock is released before WhatsApp is called.
        var team = await svc.Lock(t.Id); IDisposable lease; // team, then conversation: the order SetAttention takes
        try { lease = await svc.Lock(id); } catch { team.Dispose(); throw; }
        using (lease)
        {
            Message? done;
            try
            {
                await db.Entry(conv).ReloadAsync(); TeamEndpoints.RequireEditable(conv,u);
                done = await db.Messages.AsNoTracking().SingleOrDefaultAsync(x => x.RequestKey == key);
                if (done is null) { await svc.RequireSendable(conv, manual: true); InboxWorkflow.SetState(conv,"open"); conv.Status = "human"; conv.AssignedTo = u.Subject; conv.Revision++; await db.SaveChangesAsync(); }
            }
            finally { team.Dispose(); }
            if (done is not null) return done.ConversationId == id && done.Body == body && done.Type == "text" && done.MediaId is null ? Results.Ok(done) : throw new ArgumentException("Clave de envío reutilizada");
            return Results.Ok(await svc.Send(id, body, "human", key, actingSubject: u.Subject, actor: u, audit: "message.sent"));
        }
    }
    /// <summary>D5 (RCT-13): the inbox's outreach gate. Its own, never SEND_ENABLED or REMINDERS_SEND_ENABLED: switching those on does not open it.</summary>
    public static bool OutreachEnabled(IConfiguration config) => config["TEMPLATE_OUTREACH_ENABLED"] == "true";
    static readonly string[] Recontactable = ["booked", "cancelled-by-clinic"];
    /// <summary>The patient's future appointments a «novedad de cita» may name (RCT-4), read with the person's token after the phone check, soonest first,
    /// with their state and service so the desk tells a cancelled one from the one that replaced it.</summary>
    static async Task<List<(Guid Id, DateTimeOffset StartsAt, string Status, string? Service)>> FutureAppointments(HospitalClient hospital, Guid tenant, Contact contact, string zone, DateTimeOffset now, CancellationToken ct)
    {
        var day = HospitalClient.ClinicalDay(now, zone);
        var agenda = await hospital.GetPatientAppointmentRangeAsync(tenant, contact.PatientId!.Value, contact.Phone, day, day.AddDays(30), ct);
        return agenda.GetProperty("rows").EnumerateArray().Where(a => Recontactable.Contains(Get(a, "status")))
            .Select(a => (a.GetProperty("appointmentId").GetGuid(), a.GetProperty("scheduledStart").GetDateTimeOffset(), Get(a, "status")!,
                a.TryGetProperty("service", out var service) && service.ValueKind == JsonValueKind.Object ? Get(service, "name") : null)).Where(a => a.Item2 > now).OrderBy(a => a.Item2).ToList();
    }
    static string StatusLabel(string status) => status switch
    {
        "PENDING" or "IN_APPEAL" => "La plantilla está pendiente de aprobación en Meta.",
        "REJECTED" => "Meta rechazó la plantilla.",
        "PAUSED" or "DISABLED" => "Meta pausó o deshabilitó la plantilla.",
        "NOT_FOUND" => "La plantilla no existe en Meta para este número.",
        _ => "La plantilla no tiene la forma aprobada en Meta."
    };
    /// <summary>D5 (RCT-2): the closed catalogue for this conversation, with what Meta reports for each in the WABA of the conversation's number (one listing),
    /// whether it may be sent now, and the exact text the patient would read. For «novedad de cita», the patient's appointments to choose from.</summary>
    public static async Task<IResult> Templates(Guid id, HttpContext ctx, CrmDb db, TenantScope t, CurrentUser u, KapsoClient kapso, HospitalClient hospital, IConfiguration config, ConversationService svc, CancellationToken ct)
    {
        var conv = await db.Conversations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct); if (conv is null) return Results.NotFound();
        var contact = await db.Contacts.AsNoTracking().SingleAsync(x => x.Id == conv.ContactId, ct);
        var consent = contact.ReminderConsentAt is not null;
        if (!OutreachEnabled(config)) return Results.Ok(new { enabled = false, consent, templates = Array.Empty<object>(), appointments = Array.Empty<object>() });
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(x => x.Id == t.Id, ct);
        var channel = await db.Channels.AsNoTracking().SingleAsync(x => x.Id == conv.ChannelId, ct);
        IReadOnlyList<JsonElement> listed;
        // Meta not answering is a line on screen, not an error that hides the section (review of round 1).
        try { listed = await kapso.Templates(channel.PhoneNumberId, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ArgumentException or JsonException)
        { return Results.Ok(new { enabled = true, consent, templates = Array.Empty<object>(), appointments = Array.Empty<object>(), templatesError = "No se pudieron consultar las plantillas en Meta. Inténtelo de nuevo en unos minutos.", waiting = false }); }
        var appointments = new List<object>(); string? appointmentsError = null;
        if (contact.PatientId is null) appointmentsError = "El contacto no está vinculado a un paciente de Hospital.";
        else
            try
            {
                foreach (var (appointmentId, startsAt, status, service) in await FutureAppointments(hospital.AsUser(Identity.Bearer(ctx)), t.Id, contact, tenant.TimeZone, DateTimeOffset.UtcNow, ct))
                { var (fecha, hora) = ReminderRules.Local(startsAt, tenant.TimeZone); appointments.Add(new { appointmentId, startsAt, fecha, hora, status, service }); }
            }
            // Only «novedad de cita» needs Hospital: a refusal of the person's token is said there, and the other templates stay offered.
            catch (HospitalIntegrationException ex) when (ex.Code == "hospital.user_forbidden") { appointmentsError = "Su usuario no tiene permiso para consultar las citas en Hospital."; }
            catch (HospitalIntegrationException ex) when (ex.Code != "hospital.user_token_rejected") { appointmentsError = "No se pudieron leer las citas del paciente en Hospital."; }
        var templates = TemplateCatalog.Outreach.Select(entry =>
        {
            var template = KapsoClient.Find(listed, entry, tenant.ReminderLanguage);
            var status = template.ValueKind == JsonValueKind.Object ? Get(template, "status") ?? "UNKNOWN" : "NOT_FOUND";
            return new { name = entry.Name, purpose = entry.Purpose, status, ready = KapsoClient.CatalogTemplate(template, entry), needsAppointment = entry.Parameters.Contains("fecha"),
                preview = KapsoClient.Preview(template, entry, new Dictionary<string, string> { ["hospital"] = tenant.Name }), footer = KapsoClient.Footer(template) };
        }).ToList();
        // RCT-11: a template today still unanswered. The inbox says it is waiting instead of offering a send that would be refused.
        var since = DateTimeOffset.UtcNow.AddHours(-24);
        var waiting = await db.Messages.AnyAsync(m => m.ConversationId == id && m.Sender == "human" && m.Type == "template" && m.Status != "failed" && m.CreatedAt > since && (conv.LastInboundAt == null || m.CreatedAt > conv.LastInboundAt), ct);
        return Results.Ok(new { enabled = true, consent, templates, appointments, appointmentsError, waiting });
    }
    /// <summary>D5 (RCT-3…13): a person sends one catalogue template from a conversation whose window is closed. Every refusal comes before any effect
    /// (INV-RCT-4): gate, key, replay, permission, window, consent, insistence, catalogue and appointment, Meta re-read; then the conversation is
    /// taken as a reply takes it, and ConversationService stores the message, audit and activity before Kapso is called.</summary>
    public static async Task<IResult> SendTemplate(Guid id, TemplateInput b, HttpContext ctx, CrmDb db, TenantScope t, CurrentUser u, KapsoClient kapso, HospitalClient hospital, IConfiguration config, ConversationService svc, CancellationToken ct)
    {
        if (!OutreachEnabled(config)) return Results.Conflict(new { title = "El envío de plantillas está en pausa." });
        var key = ctx.Request.Headers["Idempotency-Key"].ToString(); ConversationService.RequireKey(key);
        var conv = await db.Conversations.SingleOrDefaultAsync(x => x.Id == id, ct); if (conv is null) return Results.NotFound();
        var request = ConversationService.TemplateRequest(b.Name, b.AppointmentId);
        IResult? Replay(Message? done) => done is null ? null : done.ConversationId == id && done.Type == "template" && done.MediaName == request ? Results.Ok(done) : throw new ArgumentException("Clave de envío reutilizada");
        if (Replay(await db.Messages.AsNoTracking().SingleOrDefaultAsync(x => x.RequestKey == key, ct)) is { } first) return first;
        var now = DateTimeOffset.UtcNow;
        async Task<IResult?> Refusal()
        {
            TeamEndpoints.RequireEditable(conv, u);
            var channel = await db.Channels.AsNoTracking().SingleAsync(x => x.Id == conv.ChannelId, ct);
            if (!channel.Enabled) return Results.Conflict(new { title = "Este número está desactivado. Un administrador puede activarlo en WhatsApp." });
            if (Rules.WithinWindow(conv.LastInboundAt, now)) return Results.Conflict(new { title = "La ventana está abierta: responde con un mensaje normal." });
            var contact = await db.Contacts.AsNoTracking().SingleAsync(x => x.Id == conv.ContactId, ct);
            if (contact.ReminderConsentAt is null) return Results.Conflict(new { title = "El paciente no ha autorizado mensajes por WhatsApp." });
            // RCT-11 (A-3): one unanswered template a day per conversation; a failed one does not count.
            var since = now.AddHours(-24);
            if (await db.Messages.AnyAsync(m => m.ConversationId == id && m.Sender == "human" && m.Type == "template" && m.Status != "failed" && m.CreatedAt > since && (conv.LastInboundAt == null || m.CreatedAt > conv.LastInboundAt), ct))
                return Results.Conflict(new { title = "Ya se envió una plantilla hoy; espera la respuesta del paciente." });
            return null;
        }
        if (await Refusal() is { } refused) return refused;
        var entry = TemplateCatalog.Outreach.FirstOrDefault(x => x.Name == b.Name) ?? throw new ArgumentException("Plantilla no disponible.");
        var needsAppointment = entry.Parameters.Contains("fecha");
        if (needsAppointment != (b.AppointmentId is not null)) throw new ArgumentException(needsAppointment ? "Elija la cita del paciente." : "Esta plantilla no lleva cita.");
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(x => x.Id == t.Id, ct);
        var values = new Dictionary<string, string> { ["hospital"] = tenant.Name };
        if (b.AppointmentId is { } appointmentId)
        {
            var contact = await db.Contacts.AsNoTracking().SingleAsync(x => x.Id == conv.ContactId, ct);
            if (contact.PatientId is null) throw new ArgumentException("Vincule el contacto a un paciente de Hospital antes de nombrar una cita.");
            List<(Guid Id, DateTimeOffset StartsAt, string Status, string? Service)> future;
            try { future = await FutureAppointments(hospital.AsUser(Identity.Bearer(ctx)), t.Id, contact, tenant.TimeZone, now, ct); }
            catch (HospitalIntegrationException ex) when (ex.Code == "hospital.patient_phone_mismatch") { throw new ArgumentException("La cita no corresponde a este paciente."); }
            var appointment = future.FirstOrDefault(a => a.Id == appointmentId);
            if (appointment.Id == Guid.Empty) throw new ArgumentException("La cita no corresponde a este paciente o ya pasó.");
            (values["fecha"], values["hora"]) = ReminderRules.Local(appointment.StartsAt, tenant.TimeZone);
        }
        // INV-RCT-1: Meta is asked again at the send, whatever the listing showed a moment before.
        var sendChannel = await db.Channels.AsNoTracking().SingleAsync(x => x.Id == conv.ChannelId, ct);
        var template = KapsoClient.Find(await kapso.Templates(sendChannel.PhoneNumberId, ct), entry, tenant.ReminderLanguage);
        if (!KapsoClient.CatalogTemplate(template, entry)) return Results.Conflict(new { title = StatusLabel(template.ValueKind == JsonValueKind.Object ? Get(template, "status") ?? "" : "NOT_FOUND") });
        // The same checks under the team and conversation locks (the order SendMessage takes), so a replay or a reply in flight is seen.
        var team = await svc.Lock(t.Id); IDisposable lease;
        try { lease = await svc.Lock(id); } catch { team.Dispose(); throw; }
        using (lease)
        {
            try
            {
                await db.Entry(conv).ReloadAsync(ct);
                if (Replay(await db.Messages.AsNoTracking().SingleOrDefaultAsync(x => x.RequestKey == key, ct)) is { } replayed) return replayed;
                if (await Refusal() is { } late) return late;
                InboxWorkflow.SetState(conv, "open"); conv.Status = "human"; conv.AssignedTo = u.Subject; conv.Revision++; await db.SaveChangesAsync(ct);
            }
            finally { team.Dispose(); }
            return Results.Ok(await svc.SendTemplate(id, entry, values, KapsoClient.Preview(template, entry, values), request, key, tenant.ReminderLanguage, u));
        }
    }
    /// <summary>RXE-C: a clinician files a file the patient sent into Hospital's record. The bytes go Kapso → this server → Hospital in memory,
    /// with the person's token (Hospital decides); Recepción keeps only the returned id, and a second save answers it (RXE-C4).</summary>
    public static async Task<IResult> SaveToRecord(Guid id, RecordAttachmentInput b, HttpContext ctx, CrmDb db, TenantScope t, CurrentUser u, KapsoClient kapso, HospitalClient hospital, ConversationService svc)
    {
        // RXE-C2 / P1 of 05-adjuntos: only the clinical profile, until the owner opens it to reception.
        if (u.Role != "doctor") throw new AccessDeniedException();
        var category = string.IsNullOrWhiteSpace(b.CategoryCode) ? "prior-study" : b.CategoryCode.Trim();
        if (category.Length > 40 || !category.All(c => char.IsAsciiLetterLower(c) || c == '-')) throw new ArgumentException("Categoría inválida.");
        var description = b.Description?.Trim(); if (description?.Length > 500) throw new ArgumentException("La descripción admite 500 caracteres.");
        var bearer = Identity.Bearer(ctx);
        var m = await db.Messages.SingleOrDefaultAsync(x => x.Id == id); if (m is null) return Results.NotFound();
        if (m.Sender != "patient" || m.Type is not ("image" or "document") || m.MediaId is null) throw new ArgumentException("Solo se guarda una imagen o un documento que envió el paciente.");
        // M-6: writing to the record is never more open than reading its clinical summary from this conversation.
        ClinicalEndpoints.RequireDoctor(u, await db.Conversations.AsNoTracking().SingleAsync(x => x.Id == m.ConversationId));
        var contact = await db.Conversations.Where(x => x.Id == m.ConversationId).Join(db.Contacts, c => c.ContactId, x => x.Id, (_, x) => x).SingleAsync();
        if (contact.PatientId is not { } patientId) throw new ArgumentException("Vincule el contacto a un paciente de Hospital antes de guardar.");
        using var lease = await svc.Lock(m.Id); await db.Entry(m).ReloadAsync();
        if (m.HospitalAttachmentId is { } saved) return Results.Ok(new RecordAttachment(saved));
        var resource = $"contact:{contact.Id:D} message:{m.Id:D}";
        // M-1: from here on the person hanging up stops nothing: the upload cannot be retried safely, so it finishes and every outcome is audited.
        var outcome = "hospital_attachment.failed:hospital.attachment_unconfirmed";
        try
        {
            (byte[] Bytes, string Type) media;
            try { media = await kapso.Download(m.MediaId, CancellationToken.None); }
            catch (ArgumentException ex) when (ex.Message == KapsoClient.TooLarge) { throw new HospitalIntegrationException("whatsapp.media_too_large", System.Net.HttpStatusCode.BadRequest); }
            catch (Exception ex) when (ex is HttpRequestException or ArgumentException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
            { throw new HospitalIntegrationException("whatsapp.media_unavailable", System.Net.HttpStatusCode.BadGateway); }
            Guid attachment;
            try { attachment = await hospital.AsUser(bearer).UploadAttachmentAsync(t.Id, patientId, media.Bytes, m.MediaName ?? $"whatsapp-{m.Id:N}", media.Type, category, b.ClinicalDate, description, CancellationToken.None); }
            catch (Exception ex) when (ex is not HospitalIntegrationException) { throw new HospitalIntegrationException("hospital.attachment_unconfirmed", System.Net.HttpStatusCode.GatewayTimeout); }
            m.HospitalAttachmentId = attachment; outcome = "hospital_attachment.saved";
            return Results.Ok(new RecordAttachment(attachment));
        }
        catch (HospitalIntegrationException ex) { outcome = "hospital_attachment.failed:" + ex.Code; throw; }
        finally
        {
            db.Audits.Add(new Audit { TenantId = t.Id, Actor = u.Subject, Action = outcome, Resource = resource }); await db.SaveChangesAsync(CancellationToken.None);
        }
    }
    public static async Task<IResult> SendMedia(Guid id, HttpContext ctx, CrmDb db, TenantScope t, CurrentUser u, KapsoClient kapso, ConversationService svc)
    {
        // A send without its key is refused before the upload and before the agent is paused or the conversation reassigned (INV-5).
        var key = ctx.Request.Headers["Idempotency-Key"].ToString(); ConversationService.RequireKey(key);
        var conv = await db.Conversations.SingleOrDefaultAsync(x => x.Id == id); if (conv is null) return Results.NotFound();
        // A retry of a file already sent answers with that send: it is never uploaded again, whatever its new media id would be.
        if (await db.Messages.AsNoTracking().SingleOrDefaultAsync(x => x.RequestKey == key) is { } done) return done.ConversationId == id ? Results.Ok(done) : throw new ArgumentException("Clave de envío reutilizada");
        TeamEndpoints.RequireEditable(conv,u);
        var form = await ctx.Request.ReadFormAsync(); var file = form.Files.GetFile("file"); if (file is null || file.Length == 0 || file.Length > 16 * 1024 * 1024) throw new ArgumentException("Archivo requerido, máximo 16 MB");
        var allowed = new[] { "application/pdf", "image/jpeg", "image/png", "audio/ogg", "audio/mpeg", "audio/mp4", "video/mp4" }; if (!allowed.Contains(file.ContentType)) throw new ArgumentException("Formato no permitido");
        var channel = await svc.RequireSendable(conv, manual: true);
        await using var stream = file.OpenReadStream(); var mid = await kapso.Upload(channel.PhoneNumberId, stream, file.FileName, file.ContentType);
        using (var teamLease = await svc.Lock(t.Id)) using (var l = await svc.Lock(id)) { await db.Entry(conv).ReloadAsync(); TeamEndpoints.RequireEditable(conv,u); InboxWorkflow.SetState(conv,"open"); conv.Status = "human"; conv.AssignedTo = u.Subject; conv.Revision++; await db.SaveChangesAsync(); }
        var type = file.ContentType.Split('/')[0]; if (type == "application") type = "document";
        return Results.Ok(await svc.Send(id, Path.GetFileName(file.FileName), "human", key, mid, type, actingSubject: u.Subject, actor: u, audit: "media.sent"));
    }
    /// <summary>The inbox page: up to 100 conversations under the filters, with what the list and the open chat need to show.</summary>
    public static async Task<List<InboxRow>> List(CrmDb db, TenantScope t, CurrentUser user, IConfiguration config, ConversationService svc, string? phone, string? phoneNumberId, string? status,string? state,string? assignment,Guid? conversationId,Guid? contactId,Guid? channelId,string? priority,string? label,string? q,int? page,bool? needsReply=null,Guid? patientId=null)
    {
            if(q?.Length>100)throw new ArgumentException("Búsqueda demasiado larga");
            // MR-46: with the hospital's agent off nobody answers an «agent» conversation; it waits for the team (F-1: shown, never rewritten).
            var agentOn=await db.Tenants.Where(x=>x.Id==t.Id).Select(x=>x.AgentEnabled).SingleAsync();
            var query=db.Conversations.AsNoTracking(); // the rows' Summary is rewritten for display below, never saved
            if(status=="human"&&!agentOn)query=query.Where(x=>x.Status=="human"||x.Status=="agent");
            else if(status=="agent"&&!agentOn)query=query.Where(x=>false);
            else if(status!=null)query=query.Where(x=>x.Status==status);
            query=query.Where(x=>(conversationId==null||x.Id==conversationId)&&(state==null||x.State==state)&&(contactId==null||x.ContactId==contactId)&&(channelId==null||x.ChannelId==channelId)&&(priority==null||x.Priority==priority));
            if(!string.IsNullOrEmpty(phone)){var hash=Rules.PhoneHash(phone,config["PHONE_HASH_KEY"]!);query=query.Where(x=>db.Contacts.Any(c=>c.Id==x.ContactId&&c.PhoneHash==hash));}
            // E-8: Hospital opens a patient's conversation by its opaque id, never by the phone (PHI in a URL); Contacts is tenant-filtered.
            if(patientId is {} pid)query=query.Where(x=>db.Contacts.Any(c=>c.Id==x.ContactId&&c.PatientId==pid));
            if(!string.IsNullOrEmpty(phoneNumberId))query=query.Where(x=>db.Channels.Any(c=>c.Id==x.ChannelId&&c.PhoneNumberId==phoneNumberId));
            if(assignment=="mine")query=query.Where(x=>x.AssignedTo==user.Subject);
            if(assignment?.StartsWith("member:",StringComparison.Ordinal)==true){var subject=assignment[7..];query=query.Where(x=>x.AssignedTo==subject);}
            if(assignment=="unassigned")query=query.Where(x=>x.AssignedTo==null);
            if(!string.IsNullOrEmpty(label)){var needle=InboxWorkflow.Labels(label);query=query.Where(x=>(", "+x.Labels+", ").Contains(", "+needle+", "));}
            if(!string.IsNullOrWhiteSpace(q)){
                // MR-53: names and phones are encrypted, so contacts are matched as CrmEndpoints.Contacts does; labels are plain text.
                var term=q.Trim();var labelNeedle=term.ToLowerInvariant();var matched=new List<Guid>();
                await foreach(var c in db.Contacts.AsNoTracking().AsAsyncEnumerable())if(CrmEndpoints.ContactMatches(c,term))matched.Add(c.Id);
                // ponytail: the matched ids travel as one array parameter; a hospital with tens of thousands of matches would want a search index.
                query=query.Where(x=>matched.Contains(x.ContactId)||x.Labels.Contains(labelNeedle));
            }
            // RB-2: filtered and ordered before the page is cut, longest waiting first.
            var ordered=needsReply==true?LongestWaiting(NeedsReply(query,db,user.Subject,agentOn),db,agentOn)
                :query.OrderByDescending(x=>x.Priority=="urgent"?3:x.Priority=="high"?2:x.Priority=="normal"?1:0).ThenByDescending(x=>x.UpdatedAt).ThenBy(x=>x.Id);
            var conv=await ordered.Skip((Math.Clamp(page??1,1,10000)-1)*100).Take(100).ToListAsync();
            var ids=conv.Select(x=>x.Id).ToArray();
            var unread=await db.Messages.Where(x=>ids.Contains(x.ConversationId)&&x.Sender=="patient"&&!x.IsHistory&&!db.ConversationReads.Any(r=>r.ConversationId==x.ConversationId&&r.Subject==user.Subject&&r.LastReadAt>=x.ReceivedAt)).GroupBy(x=>x.ConversationId).Select(g=>new{Id=g.Key,Count=g.Count()}).ToDictionaryAsync(x=>x.Id,x=>x.Count);
            var contacts = await db.Contacts.Where(x => conv.Select(v => v.ContactId).Contains(x.Id)).ToDictionaryAsync(x => x.Id);
            var channels = await db.Channels.ToDictionaryAsync(x => x.Id);
            // MR-47: the agent's handoff stays visible until a person answers or takes the conversation.
            var handoffs=(await db.Activities.AsNoTracking().Where(a=>a.ConversationId!=null&&ids.Contains(a.ConversationId.Value)&&a.Kind=="handoff").ToListAsync())
                .GroupBy(a=>a.ConversationId!.Value).ToDictionary(g=>g.Key,g=>g.MaxBy(a=>a.CreatedAt)!);
            var replied=await db.Messages.Where(m=>ids.Contains(m.ConversationId)&&m.Sender=="human").GroupBy(m=>m.ConversationId).Select(g=>new{g.Key,At=g.Max(m=>m.CreatedAt)}).ToDictionaryAsync(x=>x.Key,x=>x.At);
            InboxHandoff? Handoff(Conversation c)=>c.Status=="human"&&handoffs.GetValueOrDefault(c.Id) is {ActorRole:"agent_ai"} h&&!(replied.TryGetValue(c.Id,out var at)&&at>h.CreatedAt)?new(ActivityFeed.DisplayBody(h),h.CreatedAt):null;
            SendBlock? Block(Conversation c,bool manual)=>channels.GetValueOrDefault(c.ChannelId) is {} ch?svc.SendBlock(c,ch,manual):null;
            // F-2: a closed window does not stop the agent: the patient's next message reopens it.
            SendBlock? AgentBlock(Conversation c)=>Block(c,false) is {Code:not "window"} b?b:null;
            foreach(var c in conv)c.Summary=ActivityFeed.Shown(c.Summary); // OQ-12: the handoff reason also travels as Summary
            return conv.Select(x => new InboxRow(x, contacts.GetValueOrDefault(x.ContactId), channels.GetValueOrDefault(x.ChannelId), unread.GetValueOrDefault(x.Id), Block(x,true), AgentBlock(x), Handoff(x))).ToList();
    }
    // RB-2 (docs/backend-ola37.md §Lenguaje). A patient message is unanswered while no later reply that did not fail exists (OQ-B6): a person's,
    // or the agent's while the agent attends (OQ-B1). People attend it when it is «human», or «agent» with the hospital's agent off (MR-46).
    // ponytail: cost grows with the messages of every unresolved conversation (a NOT EXISTS per patient message), on each filtered page and on
    // every /overview read; the way up is a denormalised «waiting since» column on Conversation (migration). EXPLAIN ANALYZE pending real volume.
    static IQueryable<Message> Unanswered(CrmDb db, bool agentOn) =>
        db.Messages.Where(m => m.Sender == "patient" && !m.IsHistory && !db.Messages.Any(r => r.ConversationId == m.ConversationId && r.CreatedAt > m.CreatedAt && r.Status != "failed"
            && (r.Sender == "human" || (r.Sender == "agent" && agentOn && db.Conversations.Any(c => c.Id == m.ConversationId && c.Status == "agent")))));
    /// <summary>Open conversations with an unanswered patient message that people attend or <paramref name="subject"/> has not read.</summary>
    public static IQueryable<Conversation> NeedsReply(IQueryable<Conversation> query, CrmDb db, string subject, bool agentOn)
    {
        var unanswered = Unanswered(db, agentOn);
        return query.Where(x => x.State != "resolved" && x.State != "snoozed" && x.Status != "closed" && unanswered.Any(m => m.ConversationId == x.Id
            && (x.Status == "human" || (x.Status == "agent" && !agentOn) || !db.ConversationReads.Any(rd => rd.ConversationId == x.Id && rd.Subject == subject && rd.LastReadAt >= m.ReceivedAt))));
    }
    /// <summary>Longest waiting first: by the first unanswered patient message.</summary>
    static IOrderedQueryable<Conversation> LongestWaiting(IQueryable<Conversation> query, CrmDb db, bool agentOn)
    {
        var unanswered = Unanswered(db, agentOn);
        return query.OrderBy(x => unanswered.Where(m => m.ConversationId == x.Id).Min(m => (DateTimeOffset?)m.CreatedAt)).ThenBy(x => x.Id);
    }
    /// <summary>Every conversation label in use in this hospital, for the inbox filter.</summary>
    public static async Task<List<string>> Labels(CrmDb db) =>
        (await db.Conversations.Where(x => x.Labels != "").Select(x => x.Labels).Distinct().ToListAsync())
            .SelectMany(x => x.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Distinct().Order(StringComparer.Ordinal).Take(200).ToList();
    public static async Task<IResult> SetAttention(Guid id, ConversationInput b, CrmDb db, CurrentUser u, TenantScope t, ConversationService svc)
    {
            using var teamLease = await svc.Lock(t.Id); using var lease = await svc.Lock(id); var conv = await db.Conversations.SingleOrDefaultAsync(x => x.Id == id); if (conv is null) return Results.NotFound();
            TeamEndpoints.RequireEditable(conv,u);
            if(b.ExpectedRevision is {} revision && revision != conv.Revision)return Results.Conflict(new{title="La conversación cambió. Actualice antes de guardar."});
            if (b.Status is not ("human" or "agent" or "closed")) throw new ArgumentException("Estado inválido");
            if (b.AssignedTo != null && !await db.Members.AnyAsync(x => x.Subject == b.AssignedTo && !x.Disabled)) throw new ArgumentException("Usuario no disponible");
            if (!u.Admin && b.AssignedTo != null && b.AssignedTo != u.Subject) throw new AccessDeniedException();
            if(b.Status=="closed")InboxWorkflow.SetState(conv,"resolved");
            else if(b.Status=="agent"||conv.State=="resolved")InboxWorkflow.SetState(conv,"open");
            conv.Status = b.Status; conv.AssignedTo = b.AssignedTo; conv.Revision++; conv.UpdatedAt = DateTimeOffset.UtcNow;
            db.Activities.Add(new Activity { TenantId = t.Id, ContactId = conv.ContactId, ConversationId = id, Actor = u.Name, ActorRole = u.Role, ActorSubject = u.Subject, Kind = "handoff", Body = b.Status == "agent" ? "Atención automática reanudada." : b.Status == "closed" ? "Conversación cerrada." : $"{u.Name} tomó la conversación." });
            CrmEndpoints.Audit(db, t, u, "conversation." + b.Status, id); await db.SaveChangesAsync(); return Results.Ok(conv);
    }
    public static void MapWhatsApp(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapGet("/conversations", List);
        api.MapGet("/conversations/labels", Labels);
        api.MapGet("/conversations/{id:guid}/messages", async (Guid id, CrmDb db) => await Messages(id, db) is { } messages ? Results.Ok(messages) : Results.NotFound());
        api.MapPost("/conversations/{id:guid}/messages", SendMessage);
        api.MapPost("/conversations/{id:guid}/media", SendMedia).DisableAntiforgery();
        api.MapGet("/conversations/{id:guid}/templates", Templates);
        api.MapPost("/conversations/{id:guid}/templates", SendTemplate);
        api.MapGet("/messages/{id:guid}/media", async (Guid id, CrmDb db, KapsoClient kapso) =>
        {
            var m = await db.Messages.SingleOrDefaultAsync(x => x.Id == id); if (m?.MediaId is null) return Results.NotFound(); var media = await kapso.Download(m.MediaId); return Results.File(media.Bytes, media.Type, fileDownloadName: m.MediaName ?? "archivo", enableRangeProcessing: true);
        });
        api.MapPost("/messages/{id:guid}/hospital-attachment", SaveToRecord);
        api.MapPatch("/conversations/{id:guid}", SetAttention);
        // The four below, and only they, are what the platform owner operates here; POST /channels takes a caller-supplied number and stays closed to it.
        api.MapGet("/channels", async (CrmDb db) => await db.Channels.ToListAsync()).WithMetadata(new PlatformOperable());
        api.MapPost("/channels", async (ChannelInput b, CrmDb db, CurrentUser u, TenantScope t, KapsoClient k, IConfiguration c) =>
        {
            u.RequireAdmin(); Rules.Required(b.PhoneNumberId, 50); GeneralNumber.RequireNotPlatformNumber(b.PhoneNumberId, c); var raw = await k.Platform(HttpMethod.Get, "whatsapp/phone_numbers/" + Uri.EscapeDataString(b.PhoneNumberId));
            var number = raw.TryGetProperty("data", out var d) ? d : raw;
            var customer = number.TryGetProperty("customer_id", out var cust) ? cust.GetString() : null;
            var tenant = await db.Tenants.SingleAsync(x => x.Id == t.Id);
            var expected = tenant.KapsoCustomerId ?? c[$"Kapso:Tenants:{t.Id}:CustomerId"];
            var initial = (c["BOOTSTRAP_TENANT_ID"] ?? DemoSeed.TenantId.ToString()) == t.Id.ToString() && b.PhoneNumberId == c["KAPSO_PHONE_NUMBER_ID"];
            if (!initial && (string.IsNullOrEmpty(expected) || customer != expected)) throw new AccessDeniedException();
            if (b.DoctorId is not null && !await db.Members.AnyAsync(x => x.Subject == b.DoctorId && x.Role == "doctor" && !x.Disabled)) throw new ArgumentException("Seleccione un doctor activo de este hospital");
            var coexistence = number.TryGetProperty("is_coexistence", out var coexist) && coexist.ValueKind == JsonValueKind.True;
            if (b.Coexistence && !coexistence) throw new ArgumentException("Kapso todavía no reporta coexistencia activa para este número");
            var row = new Channel { TenantId = t.Id, Name = Rules.Required(b.Name), PhoneNumberId = b.PhoneNumberId, DoctorId = b.DoctorId, Coexistence = coexistence, Enabled = false, KapsoCustomerId = customer }; db.Add(row); CrmEndpoints.Audit(db, t, u, "channel.created", row.Id); await db.SaveChangesAsync(); return Results.Ok(row);
        });
        api.MapPatch("/channels/{id:guid}", SetEnabled).WithMetadata(new PlatformOperable());
        api.MapPost("/channels/onboarding", async (WhatsAppOnboarding onboarding, CancellationToken ct) => await onboarding.Start(ct)).WithMetadata(new PlatformOperable());
        api.MapPost("/channels/sync", async (WhatsAppOnboarding onboarding, CancellationToken ct) => await onboarding.Sync(ct)).WithMetadata(new PlatformOperable());
        app.MapPost("/webhooks/kapso", Receive);
    }
    public static async Task<IResult> SetEnabled(Guid id, ChannelState b, CrmDb db, CurrentUser u, TenantScope t)
    {
        u.RequireAdminOrPlatform(); var row = await db.Channels.SingleOrDefaultAsync(x => x.Id == id); if (row is null) return Results.NotFound();
        // On behalf, a number is never switched on if that would start automatic sends: Channel.Enabled gates both the
        // agent's replies and the appointment reminders that go out on the reminder number. Pausing is always allowed.
        if (u.Platform && b.Enabled)
        {
            var auto = await db.Tenants.Where(x => x.Id == t.Id).Select(x => new { x.AgentEnabled, Reminders = x.RemindersEnabled && x.ReminderChannelId == id }).SingleAsync();
            if (auto.AgentEnabled) return Results.Conflict(new { title = "El agente de esta recepción está activo: habilitar el número lo haría contestar. Puede habilitarlo el Administrador del hospital.", code = "agent_enabled" });
            if (auto.Reminders) return Results.Conflict(new { title = "Los recordatorios de citas de esta recepción salen por este número: habilitarlo los reanudaría. Puede habilitarlo el Administrador del hospital.", code = "reminders_enabled" });
        }
        row.Enabled = b.Enabled; CrmEndpoints.Audit(db, t, u, u.Platform && !b.Enabled ? "channel.paused" : "channel.enabled", id); await db.SaveChangesAsync(); return Results.Ok(row);
    }
    public static async Task<IResult> Receive(HttpContext ctx, CrmDb db, TenantScope scope, IConfiguration config, ILoggerFactory logs)
    {
        if (await Body(ctx) is not { } body) return Results.StatusCode(413);
        if (!Rules.VerifySignature(body, ctx.Request.Headers["X-Webhook-Signature"].ToString(), config["KAPSO_WEBHOOK_SECRET"] ?? "")) return Results.Unauthorized();
        // A signed body that is not the expected shape is refused whole, before anything is written.
        JsonDocument json; JsonElement[] items;
        try
        {
            json = JsonDocument.Parse(body); var root = json.RootElement;
            items = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("batch", out var batch) && batch.ValueKind == JsonValueKind.True ? root.GetProperty("data").EnumerateArray().ToArray() : [root];
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { return Results.BadRequest(); }
        using var owned = json;
        if (items.Any(x => x.ValueKind != JsonValueKind.Object)) return Results.BadRequest();
        foreach (var item in items)
        {
            var pid = Get(item, "phone_number_id"); if (pid is null) continue;
            var channel = await db.Channels.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.PhoneNumberId == pid); if (channel is null) continue;
            scope.Id = channel.TenantId;
            channel.LastWebhookAt=DateTimeOffset.UtcNow;
            // A transaction-wide channel lock serializes duplicate deliveries and contact creation.
            await using var tx = await db.Database.BeginTransactionAsync(); var key = BitConverter.ToInt64(channel.Id.ToByteArray(), 0);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})");
            var eventName = ctx.Request.Headers["X-Webhook-Event"].ToString();
            var fingerprint = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(item.GetRawText())));
            var receiptKey = ctx.Request.Headers["X-Idempotency-Key"].ToString() + ":" + eventName + ":" + fingerprint;
            if (await db.Receipts.AnyAsync(x => x.Key == receiptKey)) { await tx.CommitAsync(); continue; }
            db.Receipts.Add(new Receipt { TenantId = scope.Id, Key = receiptKey });
            if (item.TryGetProperty("message", out var msg) && item.TryGetProperty("conversation", out var conversation)) {
                // A skipped item keeps its receipt, so a redelivery skips it too. The log names only why and where: no phone, body or id (INV-8).
                if (await Ingest(item, msg, conversation, channel, eventName, db, scope, config) is { } skipped)
                    logs.CreateLogger("Recepcion.Webhook").LogWarning("Kapso webhook item skipped: {Reason}. Tenant {TenantId}, channel {ChannelId}.", skipped, channel.TenantId, channel.Id);
            }
            await db.SaveChangesAsync(); await tx.CommitAsync(); db.ChangeTracker.Clear();
        }
        return Results.Ok(new { accepted = true });
    }
    /// <summary>One received item, from the webhook or (A01, <paramref name="recovered"/> not null) from MessageRecovery: the same contact, conversation,
    /// type, media and body (INV-10). A recovered one never touches consent nor makes a Job (INV-2, INV-8); its conversation goes to a person, with one
    /// handoff per conversation in <paramref name="recovered"/>, the pass's set (INV-3).</summary>
    internal static async Task<string?> Ingest(JsonElement root, JsonElement msg, JsonElement conversation, Channel ch, string evt, CrmDb db, TenantScope scope, IConfiguration config, HashSet<Guid>? recovered = null)
    {
        // Messages are reconciled by their WhatsApp id (echoes, status updates): without one the item is skipped, the rest of the batch goes on.
        var external = Get(msg, "id"); if (external is null) return "message without id"; var k = msg.TryGetProperty("kapso", out var ka) ? ka : default;
        var status = Get(k, "status") ?? "received"; var existing = await db.Messages.SingleOrDefaultAsync(x => x.ExternalId == external);
        if (existing != null) { if (recovered is null && (status == "read" || status == "failed" || (status == "delivered" && existing.Status != "read") || (status == "sent" && existing.Status is "sending" or "uncertain"))) existing.Status = status; return null; }
        var phone = Get(conversation, "phone_number") ?? Get(msg, "from") ?? Get(msg, "to"); if (string.IsNullOrEmpty(phone)) return null;
        string hash; try { hash = Rules.PhoneHash(Rules.WaId(phone), config["PHONE_HASH_KEY"]!); }
        catch (ArgumentException)
        {
            // Criterio 30: an 8-digit wa_id is unusable. When its digits are those of a stored contact, its card says so once; nothing else happens.
            var digits = new string(phone.Where(char.IsAsciiDigit).ToArray());
            if (digits.Length == 8 && phone.All(c => char.IsAsciiDigit(c) || c == '+') && await db.Contacts.Where(x => x.PhoneHash == Rules.PhoneHash(digits, config["PHONE_HASH_KEY"]!)).Select(x => (Guid?)x.Id).SingleOrDefaultAsync() is { } known
                && !await db.Activities.AnyAsync(a => a.ContactId == known && a.Kind == "unusable_phone"))
                db.Activities.Add(new Activity { TenantId = scope.Id, ContactId = known, Actor = "WhatsApp", ActorRole = "system", Kind = "unusable_phone",
                    Body = "Un número de WhatsApp extranjero coincide con los dígitos de este contacto; no se respondió." });
            return "unusable phone number";
        } var contact = await db.Contacts.SingleOrDefaultAsync(x => x.PhoneHash == hash);
        if (contact is null) { contact = new Contact { TenantId = scope.Id, Name = Get(conversation, "contact_name") ?? "Paciente", Phone = Rules.WaId(phone), PhoneHash = hash }; db.Add(contact); db.Activities.Add(new Activity{TenantId=scope.Id,ContactId=contact.Id,Actor="WhatsApp",ActorRole="system",Kind="contact_created",Body="Contacto creado automáticamente al recibir su primera conversación de WhatsApp."}); }
        var conv = await db.Conversations.SingleOrDefaultAsync(x => x.ChannelId == ch.Id && x.ContactId == contact.Id);
        if (conv is null) { conv = new Conversation { TenantId = scope.Id, ChannelId = ch.Id, ContactId = contact.Id, ExternalId = Get(conversation, "id") ?? "", Status = (await db.Tenants.AnyAsync(x=>x.Id==scope.Id&&x.AgentEnabled))&&ch.Enabled?"agent":"human" }; db.Add(conv); db.Activities.Add(InboxWorkflow.Event(scope,conv,"WhatsApp","conversation_created","Conversación vinculada al contacto CRM.")); }
        // What the patient said, a template tap's payload first (S5: the «No más recordatorios» button is BAJA); text reads as kapso.content, as before.
        var content = WhatsAppContent.Inbound(msg, k);
        var consentCommand = recovered is null && Get(k,"direction")!="outbound" && Get(k,"origin")!="history_sync" && !(k.ValueKind==JsonValueKind.Object&&k.TryGetProperty("passive",out var consentPassive)&&consentPassive.ValueKind==JsonValueKind.True) && evt=="whatsapp.message.received" ? ReminderRules.ConsentCommand(content) : null;
        if(consentCommand is not null)
        {
            var reminderLock=BitConverter.ToInt64(ReminderRules.LockId(scope.Id).ToByteArray(),0);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({reminderLock})");
            contact.ReminderConsentAt=consentCommand=="on"?DateTimeOffset.UtcNow:null;
            db.Activities.Add(InboxWorkflow.Event(scope,conv,"WhatsApp","reminder_consent",consentCommand=="on"?"El paciente autorizó recordatorios de citas por WhatsApp.":"El paciente retiró su autorización de recordatorios."));
        }
        // Serialize with in-flight sends so an early provider echo cannot create a second row.
        var conversationLock = BitConverter.ToInt64(conv.Id.ToByteArray(), 0);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({conversationLock})");
        if(db.Entry(conv).State!=EntityState.Added)await db.Entry(conv).ReloadAsync();
        var reconciled = await db.Messages.SingleOrDefaultAsync(x => x.ExternalId == external);
        if (reconciled is not null) { if (recovered is null && (status == "read" || status == "failed" || (status == "delivered" && reconciled.Status != "read"))) reconciled.Status = status; return null; }
        var origin = Get(k, "origin"); var outbound = Get(k, "direction") == "outbound"; var history = origin == "history_sync"; var passive = k.ValueKind == JsonValueKind.Object && k.TryGetProperty("passive", out var pass) && pass.ValueKind == JsonValueKind.True;
        var type = Get(msg, "type") ?? "text";
        if (k.ValueKind == JsonValueKind.Object && k.TryGetProperty("transcript", out var transcript)) content = Get(transcript, "text") ?? content;
        string? media = null; if (msg.TryGetProperty(type, out var typeData)) media = Get(typeData, "id");
        var timestamp = SentAt(msg) ?? DateTimeOffset.UtcNow;
        db.Add(new Message { TenantId = scope.Id, ConversationId = conv.Id, ExternalId = external, Sender = outbound ? "human" : "patient", Body = content, Type = type, MediaId = media, MediaName=msg.TryGetProperty(type,out var mediaContent)?Get(mediaContent,"filename"):null, Status = status, CreatedAt = timestamp, IsHistory=history });
        // A recovered message older than the conversation's last one does not replace its preview (INV-4); it still lifts the conversation.
        if(!history){var shown=outbound?content:WhatsAppContent.Shown(content);if(recovered is null||!await db.Messages.AnyAsync(x=>x.ConversationId==conv.Id&&x.CreatedAt>timestamp))conv.LastMessage=shown.Length>160?shown[..160]:shown;conv.UpdatedAt = DateTimeOffset.UtcNow;} conv.Revision++;
        if (outbound && origin is "business_app" or "other_app" or "meta_business_agent" || passive || evt == "whatsapp.thread.standby")
        {
            // Only the echo that actually takes over from the agent is a handoff; later ones in a human conversation are just replies.
            if (conv.Status == "agent") db.Add(new Activity { TenantId = scope.Id, ConversationId = conv.Id, ContactId = contact.Id, Kind = "handoff", Actor = "WhatsApp", ActorRole = "external", Body = "Atención externa detectada. Agente automático en pausa." });
            conv.Status = "human";
        }
        if (!outbound && !history && !passive && evt == "whatsapp.message.received")
        {
            if (conv.LastInboundAt is null || timestamp > conv.LastInboundAt) conv.LastInboundAt = timestamp;
            if (recovered is not null)
            {
                // Late: nobody answered it, so a person does, never the agent (OQ-A01-2). Not ReopenOnInbound, which would hand a closed one back to the agent.
                // One already with a person gets a «recovered» note, not a handoff: a handoff would end the wait the agent's own handoff opened (I-1, criterios 62–64).
                var kind = conv.Status == "human" ? "recovered" : "handoff";
                conv.State = "open"; conv.SnoozedUntil = null; conv.Status = "human";
                if (recovered.Add(conv.Id)) db.Activities.Add(InboxWorkflow.Event(scope, conv, "Sistema", kind, MessageRecovery.Note));
                return null;
            }
            if(InboxWorkflow.ReopenOnInbound(conv,ch.Enabled&&await db.Tenants.AnyAsync(x=>x.Id==scope.Id&&x.AgentEnabled)))db.Activities.Add(InboxWorkflow.Event(scope,conv,"WhatsApp","conversation_state","Conversación reabierta por un nuevo mensaje del cliente."));
            db.Add(new Job { TenantId = scope.Id, ConversationId = conv.Id, Key = "agent:" + external });
        }
        return null;
    }
    /// <summary>The last 200 messages of a conversation, oldest first, as the inbox shows them; null if the conversation is not this tenant's.</summary>
    public static async Task<List<Message>?> Messages(Guid id, CrmDb db) =>
        await db.Conversations.AnyAsync(x => x.Id == id)
            ? (await db.Messages.AsNoTracking().Where(x => x.ConversationId == id).OrderByDescending(x => x.CreatedAt).Take(200).OrderBy(x => x.CreatedAt).ToListAsync())
                .Select(m => { if (m.Sender == "patient") m.Body = WhatsAppContent.Shown(m.Body); return m; }).ToList()
            : null;
    /// <summary>A webhook's raw body, for its signature; null over 2 MB.</summary>
    internal static async Task<byte[]?> Body(HttpContext ctx)
    {
        if (ctx.Request.ContentLength > 2 * 1024 * 1024) return null;
        using var buffer = new MemoryStream(); var bytes = new byte[8192]; int read;
        while ((read = await ctx.Request.Body.ReadAsync(bytes)) > 0) { if (buffer.Length + read > 2 * 1024 * 1024) return null; buffer.Write(bytes, 0, read); }
        return buffer.ToArray();
    }
    /// <summary>WhatsApp's send time of a message, in seconds; null when absent or out of range (milliseconds, the future), for the caller to decide.</summary>
    internal static DateTimeOffset? SentAt(JsonElement msg) => long.TryParse(Get(msg, "timestamp"), out var unix) && unix > 0 && unix <= DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds() ? DateTimeOffset.FromUnixTimeSeconds(unix) : null;
    internal static string? Get(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
}
public record SendInput(string Body);
public record TemplateInput(string Name, Guid? AppointmentId);
public record RecordAttachmentInput(string? CategoryCode, DateTimeOffset? ClinicalDate, string? Description);
public record RecordAttachment(Guid AttachmentId);
/// <summary>One inbox row. <c>SendBlock</c>: why a person cannot send now; <c>AgentBlock</c>: why the agent could not; <c>Handoff</c>: the agent passed it to the team and nobody has answered yet.</summary>
public record InboxRow(Conversation Conversation, Contact? Contact, Channel? Channel, int UnreadCount, SendBlock? SendBlock, SendBlock? AgentBlock, InboxHandoff? Handoff);
public record InboxHandoff(string Reason, DateTimeOffset At);
public record ConversationInput(string Status, string? AssignedTo, long? ExpectedRevision = null);
public record ChannelInput(string Name, string PhoneNumberId, string? DoctorId, bool Coexistence);
public record ChannelState(bool Enabled);
