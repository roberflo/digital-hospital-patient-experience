using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Recepcion.Integrations;
namespace Recepcion;

public static class HospitalEndpoints
{
    public static void MapHospital(this WebApplication app)
    {
        var api = app.MapGroup("/api/hospital").RequireAuthorization();
        api.MapGet("/contacts/{id:guid}/appointments", ContactAppointments);
        api.MapGet("/agenda", Agenda);
        api.MapGet("/availability", Availability);
        api.MapGet("/contacts/{id:guid}/visit-kind", VisitKind);
        api.MapGet("/contacts/{id:guid}/attendance", ContactAttendance);
        api.MapPost("/appointments", ChangeAppointment);
    }
    /// <summary>The visit kind the team's form proposes for a new appointment of this contact (MR-42).</summary>
    public static async Task<IResult> VisitKind(Guid id, DateTimeOffset? before, HttpContext ctx, CrmDb db, HospitalClient h, TenantScope t)
    {
        var contact = await db.Contacts.SingleOrDefaultAsync(x => x.Id == id); if (contact?.PatientId is null) return Results.NotFound(new { title = "Vincula primero el paciente del hospital" });
        return Results.Ok(new VisitKindAnswer(await h.AsUser(Identity.Bearer(ctx)).FirstOrFollowUpAsync(t.Id, contact.PatientId.Value, before ?? DateTimeOffset.UtcNow)));
    }

    /// <summary>MR-44: the linked patient's no-shows, as Hospital counts them, read as the person (MR-11).</summary>
    public static async Task<IResult> ContactAttendance(Guid id, HttpContext ctx, CrmDb db, HospitalClient h, TenantScope t)
    {
        var contact = await db.Contacts.SingleOrDefaultAsync(x => x.Id == id); if (contact?.PatientId is null) return Results.NotFound(new { title = "Vincula primero el paciente del hospital" });
        return Results.Ok(await h.AsUser(Identity.Bearer(ctx)).GetPatientAttendanceAsync(t.Id, contact.PatientId.Value, contact.Phone));
    }

    public static async Task<IResult> ContactAppointments(Guid id, DateOnly from, DateOnly to, HttpContext ctx, CrmDb db, HospitalClient h, TenantScope t)
    {
        var contact=await db.Contacts.SingleOrDefaultAsync(x=>x.Id==id);if(contact?.PatientId is null)return Results.NotFound(new{title="Vincula primero el paciente del hospital"});
        return Results.Ok(await h.AsUser(Identity.Bearer(ctx)).GetPatientAppointmentRangeAsync(t.Id,contact.PatientId.Value,contact.Phone,from,to));
    }
    public static Task<JsonElement> Agenda(DateOnly date, HttpContext ctx, HospitalClient h, TenantScope t) => h.AsUser(Identity.Bearer(ctx)).GetAgendaDayAsync(t.Id, date);
    /// <summary>The desk's slots; with a service (SRV-1, SRV-2, SRV-10) the read Hospital answers for it, the suggested duration read again once.</summary>
    public static async Task<HospitalBookingOptions> Availability(DateOnly date, Guid? doctorId, HttpContext ctx, HospitalClient h, TenantScope t, Guid? serviceId = null, int? serviceVersion = null, int? durationMinutes = null)
    {
        h = h.AsUser(Identity.Bearer(ctx));
        if (Service(serviceId, serviceVersion) is not { } service) return await h.GetAvailabilityAsync(t.Id, date, date, doctorId);
        if (durationMinutes is { } d && !HospitalClient.ServiceDuration(d)) throw new ArgumentException("Duración inválida: de 5 a 240 minutos, en múltiplos de 5.");
        return (await h.GetServiceAvailabilityAsync(t.Id, date, date, doctorId, service, durationMinutes)).Options;
    }
    static ServiceChoice? Service(Guid? id, int? version) => id is { } s ? new ServiceChoice(s, version is >= 1 ? version.Value : throw new ArgumentException("Versión del servicio requerida.")) : null;
    /// <summary>SRV-6: why Hospital did not book or move with the service, as the desk reads it.</summary>
    public static string ServiceRefusal(string code) => code switch
    {
        "scheduling.resource_conflict" => "Ese horario se acaba de ocupar: el sillón o recurso del servicio ya está reservado. Elige otro horario.",
        "scheduling.resource_unavailable" => "El recurso del servicio no está disponible. Elige otro horario o avisa a administración.",
        "scheduling.configuration_changed" or "scheduling.configuration_required" or "scheduling.service_changed" => "La configuración del servicio cambió en Hospital. Vuelve a cargar los horarios y elige de nuevo.",
        "scheduling.service_inactive" or "scheduling.service_not_found" => "El servicio ya no está activo en Hospital.",
        "scheduling.specialty_unavailable" => "La especialidad del servicio no está activada en Hospital.",
        "scheduling.clinician_service_ineligible" => "El profesional elegido no atiende ese servicio.",
        _ => "Hospital no aceptó la cita con ese servicio."
    };
    public static async Task<IResult> ChangeAppointment(AppointmentInput input, HttpContext ctx, CrmDb db, HospitalClient h, TenantScope t, CurrentUser u)
    {
        h = h.AsUser(Identity.Bearer(ctx));
        var contact = await db.Contacts.SingleOrDefaultAsync(x => x.Id == input.ContactId); if (contact?.PatientId is null) return Results.BadRequest(new { title = "Vincula el contacto al expediente del hospital" });
        if(input.Action is not("create" or "reschedule" or "cancel"))throw new ArgumentException("Acción inválida");
        if(input.Action!="create"&&input.AppointmentId is null)throw new ArgumentException("Cita requerida");
        // Refused before the idempotency receipt is written: a cancellation with no stated reason must not spend the key.
        if(input.Action=="cancel")AppointmentCancellation.From(input.CancelReason);
        // MR-42: the kind the team chose, among those Hospital publishes; none chosen, the agent's rule. Read before the key is spent.
        var visit = input.Action != "create" ? null : string.IsNullOrWhiteSpace(input.VisitKind) ? null : HospitalClient.VisitKinds.Contains(input.VisitKind) ? input.VisitKind : throw new ArgumentException("Tipo de visita inválido");
        if(input.Action!="cancel"){
            var zone=await db.Tenants.Where(x=>x.Id==t.Id).Select(x=>x.TimeZone).SingleAsync();
            if(input.ConfigurationVersion is not null&&input.ServiceId is null)throw new ArgumentException("Servicio incompleto.");
            if(!await h.IsSlotAvailableAsync(t.Id,input.DoctorId,input.StartsAt,input.DurationMinutes,zone,service:Service(input.ServiceId,input.ServiceVersion)))return Results.Conflict(new{title="El horario ya no está disponible"});
        }
        if (input.Action == "create") visit ??= await h.FirstOrFollowUpAsync(t.Id, contact.PatientId.Value, input.StartsAt);
        // 94: «staff:» plus the browser's key fits Hospital's 100 (MR-41).
        var key = Rules.Required(ctx.Request.Headers["Idempotency-Key"].ToString(), 94);
        // MR-41: the browser's key reaches Hospital on a create, checked against Hospital's format before the receipt spends it.
        var hospitalKey = input.Action == "create" ? HospitalClient.IdempotencyKey("staff:" + key) : null;
        if (await db.Receipts.AnyAsync(x => x.Key == "appointment:" + key)) return Results.Conflict(new { title = "Solicitud ya procesada. Comprueba la agenda antes de repetir." });
        var receipt = new Receipt { TenantId = t.Id, Key = "appointment:" + key };
        db.Receipts.Add(receipt); CrmEndpoints.Audit(db, t, u, "appointment.requested", contact.Id); await db.SaveChangesAsync();
        try { return await Apply(input, db, h, t, u, contact, contact.PatientId.Value, visit, hospitalKey); }
        // Hospital refused the person (401/403), or their token was refused before it was sent: nothing was applied, so the key is not spent.
        // A create that timed out is uncertain, but Hospital deduplicates it by its Idempotency-Key (MR-41): the key is freed so the same request,
        // sent again with the same key, reaches Hospital and gets the original appointment. Cancelling and moving carry no key to Hospital: those stay spent.
        catch (HospitalIntegrationException e) when (e.Code is "hospital.user_forbidden" or "hospital.user_token_rejected" || e.Code == "hospital.timeout" && hospitalKey is not null)
        { db.Receipts.Remove(receipt); await db.SaveChangesAsync(); throw; }
        // SRV-6: Hospital refused the service's booking or move (nothing applied): said by its code, and the key is free to try another slot.
        catch (HospitalIntegrationException e) when (HospitalClient.ServiceRefusals.Contains(e.Code))
        { db.Receipts.Remove(receipt); await db.SaveChangesAsync(); return Results.Conflict(new { title = ServiceRefusal(e.Code), code = e.Code }); }
    }
    static async Task<IResult> Apply(AppointmentInput input, CrmDb db, HospitalClient h, TenantScope t, CurrentUser u, Contact contact, Guid patientId, string? visit, string? hospitalKey)
    {
        void Record(string text){db.Activities.Add(new Activity{TenantId=t.Id,ContactId=contact.Id,Kind="appointment",Actor=u.Name,ActorRole=u.Role,ActorSubject=u.Subject,Body=text});}
        if (input.Action == "cancel")
        {
            var cancellation = AppointmentCancellation.From(input.CancelReason);
            await h.CancelAppointmentAsync(t.Id, patientId, contact.Phone, input.AppointmentId ?? throw new ArgumentException("Cita requerida"), reason: cancellation.Reason); Record(cancellation.CancelledByPatient ? "Cita cancelada en Hospital a petición del paciente." : "Cita cancelada en Hospital por el hospital.");await db.SaveChangesAsync();return Results.Ok(new { status = "cancelled" });
        }
        if (input.Action == "reschedule")
        {
            var appointment = input.AppointmentId ?? throw new ArgumentException("Cita requerida");
            // D5 (INV-AVC-3): a move Recepción makes is never announced to the patient as the clinic's.
            await AppointmentNotices.RescheduleFromRecepcion(db, t, appointment, input.StartsAt, () => h.RescheduleAppointmentAsync(t.Id, patientId, contact.Phone, appointment, input.DoctorId, input.StartsAt, input.DurationMinutes)); Record("Cita reprogramada en Hospital.");await db.SaveChangesAsync();return Results.Ok(new { status = "rescheduled" });
        }
        // SRV-5 (INV-SRV-1): the versions the browser read with the slot, never re-read here.
        var result=await h.CreateAppointmentAsync(t.Id, contact.Phone, new(patientId, input.DoctorId, input.StartsAt, input.DurationMinutes, visit!, input.ServiceId, input.ServiceId is null ? null : input.ServiceVersion, input.ConfigurationVersion), hospitalKey!);
        Record(result.Overlaps?"Cita registrada en Hospital con solapamiento; requiere revisión.":"Cita registrada en Hospital.");await db.SaveChangesAsync();return Results.Ok(result);
    }
}
public sealed record VisitKindAnswer(string VisitKind);
public sealed record HospitalAttendance([property: System.Text.Json.Serialization.JsonRequired] int NoShows, [property: System.Text.Json.Serialization.JsonRequired] int ConsecutiveNoShows);
/// <param name="ServiceId">D5 (SRV-5, SRV-10): with <c>ServiceVersion</c> and, when the read had a configuration, <c>ConfigurationVersion</c>, as Hospital published them.</param>
public record AppointmentInput(Guid ContactId, string Action, Guid? AppointmentId, Guid DoctorId, DateTimeOffset StartsAt, int DurationMinutes, string? CancelReason = null, string? VisitKind = null, Guid? ServiceId = null, int? ServiceVersion = null, int? ConfigurationVersion = null);
