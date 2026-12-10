using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Recepcion.Integrations;

/// <summary>Calls the hospital's existing v1 contracts. Configuration is keyed by the
/// authenticated CRM tenant, never by a URL or bearer token submitted by a patient.</summary>
public sealed partial class HospitalClient(HttpClient http, IConfiguration configuration, HospitalConnectionStore? connections = null, ILogger<HospitalClient>? log = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>A copy that speaks to Hospital as the signed-in person (MR-11): their own Keycloak token, so Hospital's permissions and
    /// audit name them. Never cached and never refreshed here; the agent, which never calls this, keeps the service account.</summary>
    public HospitalClient AsUser(string bearer) => new(http, configuration, connections, log) { userBearer = bearer, correlation = correlation, KeysOnly = KeysOnly };
    /// <summary>A candidate connection (Save): the connection comes from <c>configuration</c>, only the signing key from the store.</summary>
    public bool KeysOnly { get; init; }
    string? userBearer;
    /// <summary>Refuses up front work that would outlive the person's token: midway it would fail request after request. No-op on the service account, which renews itself.</summary>
    public void RequireUserTokenFor(Guid tenantId, TimeSpan needed)
    {
        if (userBearer is null) return;
        long expires;
        try { expires = ValidateTokenTenant(userBearer, tenantId); }
        catch (HospitalIntegrationException) { throw new HospitalIntegrationException("hospital.user_token_rejected", HttpStatusCode.Forbidden); }
        if (DateTimeOffset.FromUnixTimeSeconds(expires) - DateTimeOffset.UtcNow < needed) throw new HospitalIntegrationException("hospital.user_session_expiring", HttpStatusCode.Conflict);
    }

    public bool IsConfigured(Guid tenantId) =>
        !string.IsNullOrWhiteSpace(Tenant(tenantId)["BaseUrl"]);

    /// <summary>The hospital has no phone-search API. The caller supplies its tenant-scoped
    /// contact's linked patient id; this verifies the current hospital phone before disclosure.</summary>
    /// <param name="allowGuardian">MEN-2 (docs/agent-menores.md): the same gate also lets through a phone that is one of the patient's guardians in
    /// Hospital while Hospital says their rights still hold (<c>guardianRightsApply</c>, computed by Hospital on this very request). Only the
    /// link of a dependent passes it (MEN-6, MEN-17); the appointment paths keep the default until MEN-2's conversation has its own wave, as do
    /// prescriptions and every clinical read: the patient's own phone. Recepción never
    /// computes an age: a Hospital that does not send the fields reads as false and the guardian path stays closed.</param>
    public async Task<HospitalPatient> GetVerifiedPatientAsync(
        Guid tenantId, Guid patientId, string senderPhone, CancellationToken ct = default, bool allowGuardian = false)
    {
        var patient = await ReadAsync<HospitalPatient>(tenantId, $"v1/patients/{patientId:D}", ct);
        var sender = NormalizePhone(senderPhone);
        // Criterio 25: a phone Hospital marks for review is nobody's verified number, whatever its digits.
        var holder = sender is not null && !patient.PhoneNeedsReview && NormalizePhone(patient.Phone) == sender;
        var guardian = sender is not null && allowGuardian && patient.GuardianRightsApply && (patient.Guardians ?? []).Any(g => NormalizePhone(g.Phone) == sender);
        if (patient.PatientId != patientId || !(holder || guardian))
            throw new HospitalIntegrationException("hospital.patient_phone_mismatch", HttpStatusCode.NotFound);
        return patient with { VerifiedAsGuardian = guardian };
    }
    /// <summary>The record as Hospital has it, with no phone check: only for a person of the team, as themselves (<see cref="AsUser"/>), who sees
    /// the minors linked to a contact even after they turned 18 (MEN-6). Never for the agent.</summary>
    public async Task<HospitalPatient> GetPatientForStaffAsync(Guid tenantId, Guid patientId, CancellationToken ct = default)
    {
        if (userBearer is null) throw new InvalidOperationException("Only a person of the team reads a record without its phone.");
        var patient = await ReadAsync<HospitalPatient>(tenantId, $"v1/patients/{patientId:D}", ct);
        return patient.PatientId == patientId ? patient : throw new HospitalIntegrationException("hospital.patient_not_found", HttpStatusCode.NotFound);
    }

    /// <param name="service">D5 (SRV-1): the service the slots are for; Hospital then keeps only its eligible professionals and marks what a
    /// resource of the service would clash with. Its <c>bookingConfiguration</c> is read and an incoherent one fails closed.</param>
    /// <param name="durationMinutes">The service's duration, when it differs from the grid's (SRV-2).</param>
    public async Task<HospitalBookingOptions> GetAvailabilityAsync(Guid tenantId, DateOnly from,
        DateOnly to, Guid? clinicianId = null, CancellationToken ct = default, ServiceChoice? service = null, int? durationMinutes = null)
    {
        if (to < from || to.DayNumber - from.DayNumber > 30)
            throw new ArgumentException("Availability requires a range of at most 31 days.");
        var filter = clinicianId is { } id ? $"&clinicianId={id:D}" : "";
        if (service is not null) filter += $"&serviceId={service.ServiceId:D}&serviceVersion={service.ServiceVersion}" + (durationMinutes is { } minutes ? $"&durationMinutes={minutes}" : "");
        var options = await ReadAsync<HospitalBookingOptions>(tenantId,
            $"v1/agenda/booking-options?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}{filter}", ct);
        if (service is not null && options.BookingConfiguration is { } c && (c.ServiceId != service.ServiceId || c.ConfigurationVersion < 0
            || c.ConfigurationVersion == 0 && (c.SuggestedDurationMinutes is not null || c.Resources is { Count: > 0 })
            || c.SuggestedDurationMinutes is { } suggested && !ServiceDuration(suggested) || c.Resources is null))
            throw new HospitalIntegrationException("hospital.invalid_response", HttpStatusCode.BadGateway);
        return options;
    }
    /// <summary>A duration Hospital accepts for a service: 5–240 minutes, in steps of 5 (<c>configuration_invalid</c> otherwise).</summary>
    public static bool ServiceDuration(int minutes) => minutes is >= 5 and <= 240 && minutes % 5 == 0;
    /// <summary>SRV-2 (A-12): the service's slots and the duration they are for. With a duration already known (a second page, a tap, the desk) it is
    /// asked for at once; otherwise read without one and, when Hospital suggests another than the grid's, read again once with it.</summary>
    public async Task<(HospitalBookingOptions Options, int? Duration)> GetServiceAvailabilityAsync(Guid tenantId, DateOnly from, DateOnly to, Guid? clinicianId, ServiceChoice service, int? known = null, CancellationToken ct = default)
    {
        var options = await GetAvailabilityAsync(tenantId, from, to, clinicianId, ct, service, known);
        if (known is not null) return (options, known);
        if (options.BookingConfiguration?.SuggestedDurationMinutes is not { } suggested) return (options, null);
        if (options.Professionals.SelectMany(p => p.Days).SelectMany(d => d.Slots).All(slot => slot.DurationMinutes == suggested)) return (options, suggested);
        return (await GetAvailabilityAsync(tenantId, from, to, clinicianId, ct, service, suggested), suggested);
    }
    /// <summary>SRV-3 (A-15, enmienda 2026-12-08): a slot is offered for a service of <paramref name="duration"/> minutes when Hospital offers it free
    /// and, if it is shorter, the professional's next slots of that day follow it without a gap, free, and each offered or reserved only for its own
    /// interval («resource-reserved»: Hospital already checked the resources for this start). Any other reason, a gap or another day: no.</summary>
    public static bool CoversService(HospitalBookingDay day, HospitalSlot first, int duration)
    {
        if (!first.Offered || first.TakenBy != 0) return false;
        var end = first.StartsAt.AddMinutes(duration); var covered = first.StartsAt.AddMinutes(first.DurationMinutes);
        foreach (var next in day.Slots.Where(x => x.StartsAt > first.StartsAt).OrderBy(x => x.StartsAt))
        {
            if (covered >= end) break;
            if (next.StartsAt != covered || next.TakenBy != 0 || !(next.Offered || next.Reason == "resource-reserved")) return false;
            covered = next.StartsAt.AddMinutes(next.DurationMinutes);
        }
        return covered >= end;
    }

    /// <summary>The day agenda without the patient contact Hospital publishes on rows «por avisar» (AGB-3): Recepción has no use for it,
    /// so it reaches neither the browser nor the Google sync, which both read the day here.</summary>
    public async Task<JsonElement> GetAgendaDayAsync(Guid tenantId, DateOnly day, CancellationToken ct = default)
    {
        var agenda = await ReadAsync<System.Text.Json.Nodes.JsonObject>(tenantId, $"v1/agenda/day?clinicalDay={day:yyyy-MM-dd}", ct);
        if (agenda["rows"] is System.Text.Json.Nodes.JsonArray rows)
            foreach (var row in rows.OfType<System.Text.Json.Nodes.JsonObject>()) row.Remove("contact");
        return JsonSerializer.SerializeToElement(agenda, Json);
    }

    public static DateOnly ClinicalDay(DateTimeOffset instant, string timeZone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant,TimeZoneInfo.FindSystemTimeZoneById(timeZone)).Date);

    public async Task<bool> IsSlotAvailableAsync(Guid tenantId,Guid doctor,DateTimeOffset start,int duration,string timeZone,CancellationToken ct=default,ServiceChoice? service=null)
    {
        ValidateAppointment(doctor,start,duration);
        var day=ClinicalDay(start,timeZone);
        var options=await GetAvailabilityAsync(tenantId,day,day,doctor,ct,service,service is null?null:duration);
        var days=options.Professionals.Where(p=>p.ClinicianId==doctor).SelectMany(p=>p.Days);
        if(service is not null)return days.Any(d=>d.Slots.FirstOrDefault(slot=>slot.StartsAt==start) is {} first&&CoversService(d,first,duration));
        return days.SelectMany(d=>d.Slots).Any(slot=>slot.StartsAt==start&&slot.Offered&&slot.TakenBy==0&&slot.DurationMinutes>=duration);
    }

    public async Task<JsonElement> GetPatientAppointmentRangeAsync(Guid tenantId,Guid patientId,string phone,DateOnly from,DateOnly to,CancellationToken ct=default)
    {
        if(to<from||to.DayNumber-from.DayNumber>30)throw new ArgumentException("Consulte hasta 31 días de citas");
        await GetVerifiedPatientAsync(tenantId,patientId,phone,ct);
        return await ReadAsync<JsonElement>(tenantId,$"v1/agenda/patients/{patientId:D}?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}",ct);
    }

    /// <summary>The visit kinds Hospital publishes for a new appointment.</summary>
    public static readonly string[] VisitKinds = ["first-visit", "follow-up", "procedure", "results", "paperwork", "same-day-urgent"];
    /// <summary>MR-42/MR-43 (decided by the owner 2026-10-17): «first-visit» when Hospital has no appointment of this patient, of any date, before
    /// <paramref name="before"/> that the patient came to (Hospital decides it: no-shows, unrecorded and cancelled ones do not count), else «follow-up». One read. A suggestion, not a
    /// write: when Hospital cannot answer (no such route yet, an error, no answer in time) it is «follow-up», as every appointment was before.</summary>
    public async Task<string> FirstOrFollowUpAsync(Guid tenantId, Guid patientId, DateTimeOffset before, CancellationToken ct = default)
    {
        try
        {
            var answer = await ReadAsync<JsonElement>(tenantId, $"v1/agenda/patients/{patientId:D}/earlier?before={Uri.EscapeDataString(before.ToString("O"))}", ct);
            return answer.GetProperty("exists").GetBoolean() ? "follow-up" : "first-visit";
        }
        // A person Hospital refused is told so (MR-11); anything else Hospital could not answer is a follow-up (MR-42).
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or HospitalIntegrationException { Code: not ("hospital.user_forbidden" or "hospital.user_token_rejected") } or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException) { return "follow-up"; }
    }

    /// <summary>MR-44: Hospital's count of this patient's explicit no-shows, total and since the last appointment they came to. The patient's
    /// history, so the link is verified first, as for their appointments.</summary>
    public async Task<HospitalAttendance> GetPatientAttendanceAsync(Guid tenantId, Guid patientId, string phone, CancellationToken ct = default)
    {
        await GetVerifiedPatientAsync(tenantId, patientId, phone, ct);
        // Fails closed: a count Hospital did not send, or one that cannot be, is never shown as one.
        HospitalAttendance? answer;
        try { answer = await ReadAsync<HospitalAttendance>(tenantId, $"v1/agenda/patients/{patientId:D}/attendance", ct); }
        catch (JsonException) { answer = null; }
        return answer is { NoShows: >= 0, ConsecutiveNoShows: >= 0 } && answer.ConsecutiveNoShows <= answer.NoShows ? answer
            : throw new HospitalIntegrationException("hospital.invalid_response", HttpStatusCode.BadGateway);
    }

    /// <summary>Only ever the patient-scoped agenda: the whole day's agenda carries every other patient (MR-12).</summary>
    public async Task<JsonElement> GetPatientAppointmentsAsync(Guid tenantId, Guid patientId,
        string phone, DateOnly day, CancellationToken ct = default)
    {
        var page = await GetPatientAppointmentRangeAsync(tenantId, patientId, phone, day, day, ct);
        // Isolation comes from Hospital's patient-scoped endpoint: its rows publish no patientId (openapi.v1.json PatientAgendaRowResponse),
        // so the filter below never removes a row from the real contract. It stays only while
        // AgentIntegrationTests.PatientAgendaNeverReturnsOtherPatientsOrIdentifiers feeds day-agenda rows (with patientId) to this path.
        return JsonSerializer.SerializeToElement(page.GetProperty("rows").EnumerateArray()
            .Where(x => !x.TryGetProperty("patientId", out var owner) || owner.GetGuid() == patientId)
            .Select(x => new
            {
                appointmentId = x.GetProperty("appointmentId").GetGuid(),
                startsAt = x.GetProperty("scheduledStart").GetDateTimeOffset(),
                durationMinutes = x.GetProperty("durationMinutes").GetInt32(),
                doctor = x.GetProperty("clinicianName").GetString(),
                status = x.GetProperty("status").GetString(),
                // SRV-11: the service's name when the row has one; its resources (the chair) never leave here.
                service = x.TryGetProperty("service", out var service) && service.ValueKind == JsonValueKind.Object && service.TryGetProperty("name", out var name) ? name.GetString() : null
            }).ToArray(), Json);
    }

    /// <summary>D5 (SRV-6): what Hospital answers when a create or move with a service cannot go ahead. Named so the caller says why.</summary>
    public static readonly string[] ServiceRefusals = ["scheduling.resource_conflict", "scheduling.resource_unavailable", "scheduling.configuration_changed", "scheduling.configuration_required",
        "scheduling.service_changed", "scheduling.service_inactive", "scheduling.specialty_unavailable", "scheduling.clinician_service_ineligible", "scheduling.service_not_found"];
    /// <summary>MR-41: Hospital keeps a create's key per tenant and caller; the same key and body answers the original, another body is a
    /// 409 <c>*.idempotency_key_reused</c>. This is Hospital's own format, checked here so a key it would refuse is never sent.</summary>
    public static string IdempotencyKey(string key) =>
        System.Text.RegularExpressions.Regex.IsMatch(key, @"^[A-Za-z0-9:_-]{1,100}\z") ? key : throw new ArgumentException("Clave de idempotencia inválida.");

    public async Task<HospitalAppointmentCreated> CreateAppointmentAsync(Guid tenantId,
        string senderPhone, HospitalAppointmentCreate input, string idempotencyKey, CancellationToken ct = default)
    {
        IdempotencyKey(idempotencyKey);
        await GetVerifiedPatientAsync(tenantId, input.PatientId, senderPhone, ct);
        ValidateAppointment(input.ClinicianId, input.StartsAt, input.DurationMinutes);
        if (!VisitKinds.Contains(input.VisitKind))
            throw new ArgumentException("Unknown hospital visit kind.");
        // Hospital deliberately accepts attributed overlaps. The caller must surface Overlaps. Sent again with the same key after a timeout,
        // Hospital answers the original appointment (MR-41); nothing here retries it, and a reused key is the caller's to reconcile.
        // D5 (SRV-5, plan D-1, HD5-3): with a service, the explicit routes that keep the key, as Hospital's web chooses them; without, as before.
        var route = input.ConfigurationVersion is not null ? "v1/agenda/resource-bookings" : input.ServiceId is not null ? "v1/agenda/service-bookings" : "v1/agenda";
        if (input.ServiceId is null != input.ServiceVersion is null || input.ConfigurationVersion is not null && input.ServiceId is null) throw new ArgumentException("Servicio incompleto.");
        using var response = await SendAsync(tenantId, HttpMethod.Post, route, input, ct, idempotencyKey);
        return await ParseAsync<HospitalAppointmentCreated>(response, ct);
    }

    public async Task RescheduleAppointmentAsync(Guid tenantId, Guid patientId, string senderPhone,
        Guid appointmentId, Guid clinicianId, DateTimeOffset startsAt, int durationMinutes,
        CancellationToken ct = default)
    {
        await VerifyAppointmentAsync(tenantId, patientId, senderPhone, appointmentId, ct);
        ValidateAppointment(clinicianId, startsAt, durationMinutes);
        using var response = await SendAsync(tenantId, HttpMethod.Post,
            $"v1/agenda/{appointmentId:D}/reschedule", new { startsAt, clinicianId, durationMinutes }, ct);
    }

    /// <summary>D5 (AVC-10, HD5-2): Hospital's «por avisar» list learns that the patient got the clinic's cancellation. Always the service account:
    /// the worker calls it, never a person (INV-HD5-2). Hospital refuses an appointment no longer cancelled by the clinic with
    /// <c>scheduling.notice_requires_clinic_cancellation</c> (400).
    /// Only «notified»: Hospital lets the service account write any state there (matrix HD5-2), so Recepción never names another (INV-HD5-2).</summary>
    public async Task RecordNoticeAsync(Guid tenantId, Guid appointmentId, CancellationToken ct = default)
    {
        if (userBearer is not null) throw new InvalidOperationException("Hospital's notice is recorded by the service account, never by a person.");
        using var response = await SendAsync(tenantId, HttpMethod.Post, $"v1/agenda/{appointmentId:D}/notice", new { state = "notified" }, ct);
    }

    public async Task CancelAppointmentAsync(Guid tenantId, Guid patientId, string senderPhone,
        Guid appointmentId, CancellationToken ct = default, string reason = "patient-requested")
    {
        // The default is the agent's case: the patient asked over WhatsApp. Staff state theirs.
        var cancellation = AppointmentCancellation.From(reason);
        await VerifyAppointmentAsync(tenantId, patientId, senderPhone, appointmentId, ct);
        await PostCancelAsync(tenantId, appointmentId, cancellation, ct);
    }

    private async Task PostCancelAsync(Guid tenantId, Guid appointmentId, AppointmentCancellation cancellation, CancellationToken ct)
    {
        using var response = await SendAsync(tenantId, HttpMethod.Post,
            $"v1/agenda/{appointmentId:D}/cancel", new { reason = cancellation.Reason, cancelledByPatient = cancellation.CancelledByPatient }, ct);
    }

    public async Task<HospitalPrescriptionPage> ListIssuedPrescriptionsAsync(Guid tenantId,
        Guid patientId, string senderPhone, string? cursor = null, CancellationToken ct = default)
    {
        RequireClinicalDelivery(tenantId);
        await GetVerifiedPatientAsync(tenantId, patientId, senderPhone, ct);
        return await ListVerifiedPrescriptionsAsync(tenantId, patientId, senderPhone, cursor, ct);
    }

    private async Task<HospitalPrescriptionPage> ListVerifiedPrescriptionsAsync(Guid tenantId, Guid patientId, string senderPhone, string? cursor, CancellationToken ct)
    {
        using var response = await SendAsync(tenantId, HttpMethod.Post,
            $"v1/reception/patients/{patientId:D}/prescriptions/list", new { phone = senderPhone, cursor }, ct);
        return await ParseAsync<HospitalPrescriptionPage>(response, ct);
    }

    public async Task<Guid?> GetLatestIssuedPrescriptionIdAsync(Guid tenantId, Guid patientId, string phone, CancellationToken ct = default)
    {
        // The bridge paginates timeline order, which need not equal signing order.
        // The phone is verified once for the whole walk; the bridge rechecks it on every request.
        RequireClinicalDelivery(tenantId);
        await GetVerifiedPatientAsync(tenantId, patientId, phone, ct);
        HospitalPrescription? latest = null; string? cursor = null; var seen = new HashSet<string>();
        for (var pageNumber = 0; pageNumber < 100; pageNumber++)
        {
            var page = await ListVerifiedPrescriptionsAsync(tenantId, patientId, phone, cursor, ct);
            foreach (var id in page.PrescriptionIds)
            {
                var prescription = await GetVerifiedPrescriptionAsync(tenantId, patientId, phone, id, ct);
                if (latest is null || prescription.SignedAt > latest.SignedAt || (prescription.SignedAt == latest.SignedAt && prescription.PrescriptionId.CompareTo(latest.PrescriptionId) > 0)) latest = prescription;
            }
            if (string.IsNullOrEmpty(page.NextCursor)) return latest?.PrescriptionId;
            if (!seen.Add(page.NextCursor)) break;
            cursor = page.NextCursor;
        }
        throw new HospitalIntegrationException("hospital.prescription_history_incomplete", HttpStatusCode.BadGateway);
    }

    public async Task<HospitalPrescription> GetIssuedPrescriptionAsync(Guid tenantId,
        Guid patientId, string senderPhone, Guid prescriptionId, CancellationToken ct = default)
    {
        RequireClinicalDelivery(tenantId);
        await GetVerifiedPatientAsync(tenantId, patientId, senderPhone, ct);
        return await GetVerifiedPrescriptionAsync(tenantId, patientId, senderPhone, prescriptionId, ct);
    }

    private async Task<HospitalPrescription> GetVerifiedPrescriptionAsync(Guid tenantId, Guid patientId, string senderPhone, Guid prescriptionId, CancellationToken ct)
    {
        using var response = await SendAsync(tenantId, HttpMethod.Post,
            $"v1/reception/prescriptions/{prescriptionId:D}", new { phone = senderPhone }, ct);
        var prescription = await ParseAsync<HospitalPrescription>(response, ct);
        if (prescription.PrescriptionId != prescriptionId || prescription.PatientId != patientId
            || prescription.State != "signed" || prescription.ContentWithheld)
            throw new HospitalIntegrationException("hospital.prescription_unavailable", HttpStatusCode.NotFound);
        return prescription;
    }

    public async Task<byte[]> GetPrescriptionPdfAsync(Guid tenantId, Guid patientId,
        string senderPhone, Guid prescriptionId, CancellationToken ct = default)
    {
        // The bridge resolves the immutable owner from the prescription id. Bind that owner
        // to this CRM contact before requesting the PDF, including shared-phone households.
        await GetIssuedPrescriptionAsync(tenantId, patientId, senderPhone, prescriptionId, ct);
        // The bridge rechecks current phone and signed state before rendering.
        using var response = await SendAsync(tenantId, HttpMethod.Post,
            $"v1/reception/prescriptions/{prescriptionId:D}/pdf", new { phone = senderPhone }, ct);
        if (response.Content.Headers.ContentType?.MediaType != "application/pdf")
            throw new HospitalIntegrationException("hospital.invalid_pdf_response", HttpStatusCode.BadGateway);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    /// <summary>RXE-C3: files a document in the patient's record (Documents' multipart upload), always as the signed-in clinician
    /// (<see cref="AsUser"/>): Hospital decides who may. Hospital names the type from the content, so the declared one is only a hint.
    /// No idempotency key exists on that route: a timeout is «unconfirmed», never retried here.</summary>
    public async Task<Guid> UploadAttachmentAsync(Guid tenantId, Guid patientId, byte[] content, string fileName, string mediaType,
        string categoryCode, DateTimeOffset? clinicalDate, string? description, CancellationToken ct = default)
    {
        if (userBearer is null) throw new InvalidOperationException("A record upload is made by a person, never by the service account.");
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = MediaTypeHeaderValue.TryParse(mediaType, out var type) ? type : new("application/octet-stream");
        form.Add(file, "file", fileName);
        form.Add(new StringContent(categoryCode), "categoryCode");
        if (clinicalDate is { } date) form.Add(new StringContent(date.ToString("O")), "clinicalDate");
        if (!string.IsNullOrEmpty(description)) form.Add(new StringContent(description), "description");
        HttpResponseMessage response;
        try { response = await SendAsync(tenantId, HttpMethod.Post, $"v1/patients/{patientId:D}/attachments", form, ct); }
        catch (HttpRequestException) { throw new HospitalIntegrationException("hospital.unavailable", HttpStatusCode.ServiceUnavailable); }
        // Nit 1: «patient not found» only when Hospital says so; any other 404 stays generic.
        catch (HospitalIntegrationException ex) when (PatientMissing.Contains(ex.Code)) { throw new HospitalIntegrationException("hospital.patient_not_found", HttpStatusCode.NotFound); }
        catch (HospitalIntegrationException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { throw new HospitalIntegrationException("hospital.http_404", HttpStatusCode.NotFound); }
        catch (HospitalIntegrationException ex) when (ex.StatusCode == HttpStatusCode.Conflict) { throw new HospitalIntegrationException("hospital.attachment_conflict", HttpStatusCode.Conflict); }
        catch (HospitalIntegrationException ex) when (ex.Code == "hospital.timeout") { throw new HospitalIntegrationException("hospital.attachment_unconfirmed", HttpStatusCode.GatewayTimeout); }
        catch (HospitalIntegrationException ex) when (ex.Code.StartsWith("hospital.http_5", StringComparison.Ordinal)) { throw new HospitalIntegrationException("hospital.unavailable", HttpStatusCode.ServiceUnavailable); }
        using (response)
        {
            try { return (await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct)).GetProperty("attachmentId").GetGuid(); }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            { throw new HospitalIntegrationException("hospital.invalid_response", HttpStatusCode.BadGateway); }
        }
    }

    /// <summary>Hospital's codes for a patient (or encounter) its pipeline did not find.</summary>
    static readonly HashSet<string> PatientMissing = ["patient.not_found", "clinical_record.patient.not_found", "clinical.encounter_not_found", "clinical_record.encounter.not_found"];

    private async Task VerifyAppointmentAsync(Guid tenantId, Guid patientId, string phone,
        Guid appointmentId, CancellationToken ct)
    {
        await GetVerifiedPatientAsync(tenantId, patientId, phone, ct);
        var row = await ReadAsync<HospitalAppointmentRow>(tenantId,
            $"v1/agenda/{appointmentId:D}?patientId={patientId:D}", ct);
        if (row.PatientId != patientId || row.AppointmentId != appointmentId)
            throw new HospitalIntegrationException("hospital.appointment_unavailable", HttpStatusCode.NotFound);
    }

    private void RequireClinicalDelivery(Guid tenantId)
    {
        if (!bool.TryParse(Tenant(tenantId)["AllowClinicalDelivery"], out var allow) || !allow || !UseReceptionBridge(tenantId))
            throw new HospitalIntegrationException("hospital.clinical_delivery_not_authorized", HttpStatusCode.Forbidden);
    }

    private bool UseReceptionBridge(Guid tenantId) =>
        bool.TryParse(Tenant(tenantId)["UseReceptionBridge"], out var use) && use;

    private IConfigurationSection Tenant(Guid tenantId)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant is required.");
        return connections is not null && !KeysOnly ? connections.Section(tenantId) : configuration.GetSection($"Hospital:Tenants:{tenantId:D}");
    }

    private async Task<T> ReadAsync<T>(Guid tenantId, string path, CancellationToken ct)
    {
        using var response = await SendAsync(tenantId, HttpMethod.Get, path, null, ct);
        return await ParseAsync<T>(response, ct);
    }

    private static async Task<T> ParseAsync<T>(HttpResponseMessage response, CancellationToken ct) =>
        await response.Content.ReadFromJsonAsync<T>(Json, ct)
        ?? throw new HospitalIntegrationException("hospital.empty_response", HttpStatusCode.BadGateway);

    private async Task<HttpResponseMessage> SendAsync(Guid tenantId, HttpMethod method,
        string path, object? body, CancellationToken ct, string? idempotencyKey = null)
    {
        var tenant = Tenant(tenantId);
        if (!Uri.TryCreate(tenant["BaseUrl"]?.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri)
            || baseUri.Scheme is not ("https" or "http") || !string.IsNullOrEmpty(baseUri.UserInfo)
            || !string.IsNullOrEmpty(baseUri.Query) || !string.IsNullOrEmpty(baseUri.Fragment))
            throw new HospitalIntegrationException("hospital.not_configured", HttpStatusCode.ServiceUnavailable);
        var token = userBearer ?? await GetTokenAsync(tenantId, tenant, ct);
        // A person's token that is not this hospital's, or about to expire, is theirs to renew: a 403, never a 401 that loops the login.
        try { ValidateTokenTenant(token, tenantId); }
        catch (HospitalIntegrationException) when (userBearer is not null) { throw new HospitalIntegrationException("hospital.user_token_rejected", HttpStatusCode.Forbidden); }
        using var request = new HttpRequestMessage(method, new Uri(baseUri, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-Correlation-Id", (correlation ?? Guid.NewGuid()).ToString("D"));
        if (idempotencyKey is not null) request.Headers.Add("Idempotency-Key", idempotencyKey);
        // A multipart body (RXE-C3) goes as built; everything else is JSON.
        if (body is not null) request.Content = body as HttpContent ?? JsonContent.Create(body, options: Json);
        HttpResponseMessage response;
        // HttpClient.Timeout, not the caller giving up. Hospital may still have applied a write: never retried here.
        try { response = await http.SendAsync(request, ct); }
        catch (TaskCanceledException ex) when (ex.InnerException is TimeoutException && !ct.IsCancellationRequested)
        { throw new HospitalIntegrationException("hospital.timeout", HttpStatusCode.GatewayTimeout); }
        if (!response.IsSuccessStatusCode)
        {
            var status = response.StatusCode;
            var code = $"hospital.http_{(int)status}";
            if (userBearer is not null && status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                response.Dispose();
                throw new HospitalIntegrationException(status == HttpStatusCode.Forbidden ? "hospital.user_forbidden" : "hospital.user_token_rejected", HttpStatusCode.Forbidden);
            }
            // A token Hospital no longer accepts (revoked, rotated keys) is dropped; the next request asks for a new one, this one is not retried.
            // Only the entry holding the rejected token: one another request has just stored stays.
            if (status == HttpStatusCode.Unauthorized) foreach (var entry in Tokens.Where(e => e.Key.Tenant == tenantId && e.Value.Token == token)) Tokens.TryRemove(entry);
            var commercial=path.StartsWith("v1/commercial/",StringComparison.Ordinal);
            // RXE-C5: Documents names why it refused a file (type, size); the code carries no PHI, the response's text is never read.
            var documents=body is MultipartFormDataContent && status is HttpStatusCode.BadRequest or HttpStatusCode.NotFound;
            // A keyed create refused for its key is named (MR-41): the caller reconciles it instead of reading a generic 409.
            if(commercial || documents || idempotencyKey is not null && status==HttpStatusCode.Conflict || status is HttpStatusCode.Conflict or HttpStatusCode.BadRequest && path.StartsWith("v1/agenda",StringComparison.Ordinal) && method==HttpMethod.Post)
            {
                try
                {
                    var problem=await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                    if(problem.TryGetProperty("code",out var value)&&value.GetString() is {} named && (commercial || documents
                        ? (commercial ? named.StartsWith("commercial.",StringComparison.Ordinal) : named.StartsWith("documents.",StringComparison.Ordinal) || PatientMissing.Contains(named)) && named.Length<100 && named.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '_')
                        : named is "scheduling.idempotency_key_reused" or "patient.idempotency_key_reused" || ServiceRefusals.Contains(named)))code=named;
                }
                catch(JsonException) { }
            }
            response.Dispose();
            // Never put PHI-bearing response text, URLs or tokens into exception messages.
            throw new HospitalIntegrationException(code, status);
        }
        return response;
    }

    // ponytail: one dictionary per process, never trimmed (one entry per hospital credential) and with no lock: two requests on a cold or
    // expiring entry both ask Keycloak, and each replica keeps its own. Keyed by tenant as well as credential, so a token never crosses
    // hospitals; the credential (signing key's kid, or the secret's hash) is in the key so a rotated one is tested, not answered from here.
    static readonly ConcurrentDictionary<(Guid Tenant, string Endpoint, string ClientId, string Secret), (string Token, DateTimeOffset Until)> Tokens = new();

    private async Task<string> GetTokenAsync(Guid tenantId, IConfigurationSection tenant, CancellationToken ct)
    {
        if (tenant["AccessToken"] is { Length: > 0 } token) return token;
        if (!Uri.TryCreate(tenant["TokenEndpoint"], UriKind.Absolute, out var endpoint)
            || endpoint.Scheme is not ("https" or "http")
            || !string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Fragment)
            || string.IsNullOrWhiteSpace(tenant["ClientId"]))
            throw new HospitalIntegrationException("hospital.credentials_missing", HttpStatusCode.ServiceUnavailable);
        var clientId = tenant["ClientId"]!; var secret = tenant["ClientSecret"];
        // MR-38: with a connection store the hospital signs with its own key (client-jwt); the audience is Keycloak's
        // public issuer, the only one it accepts even when reached through KEYCLOAK_INTERNAL_ISSUER (spike 2026-10-17).
        using var signing = connections is not null && configuration["Auth:Authority"] is { Length: > 0 } ? await connections.SigningKeyAsync(tenantId, ct: ct) : null;
        if (signing is null && string.IsNullOrWhiteSpace(secret))
            throw new HospitalIntegrationException("hospital.credentials_missing", HttpStatusCode.ServiceUnavailable);
        var key = (tenantId, endpoint.AbsoluteUri, clientId, signing is not null ? HospitalConnectionStore.Jwk(signing)["kid"] : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret!))));
        if (Tokens.TryGetValue(key, out var kept) && kept.Until > DateTimeOffset.UtcNow) return kept.Token;
        var form = new Dictionary<string, string> { ["grant_type"] = "client_credentials", ["client_id"] = clientId };
        HttpResponseMessage response;
        if (signing is not null)
        {
            response = await PostTokenAsync(endpoint, new(form) { ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer", ["client_assertion"] = ClientAssertion(signing, clientId, configuration["Auth:Authority"]!) }, ct);
            // A secret client (an account not yet turned into client-jwt by Hospital's reconciler, deploy step 2, or an explicit
            // per-hospital Hospital__Tenants__<id>__ClientSecret / PUT connection) answers the key with invalid_client: only then,
            // and only if this hospital has a secret, it is tried. Deploy step 3 removes the shared one; this branch stays.
            if (!string.IsNullOrWhiteSpace(secret) && await IsInvalidClientAsync(response, ct))
            {
                log?.LogWarning("hospital.token_fallback {Tenant}", tenantId);
                response.Dispose(); response = await PostTokenAsync(endpoint, new(form) { ["client_secret"] = secret }, ct);
            }
        }
        else response = await PostTokenAsync(endpoint, new(form) { ["client_secret"] = secret! }, ct);
        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new HospitalIntegrationException("hospital.token_request_failed", HttpStatusCode.ServiceUnavailable);
            var payload = await ParseAsync<JsonElement>(response, ct);
            var issued = payload.GetProperty("access_token").GetString()
                ?? throw new HospitalIntegrationException("hospital.token_missing", HttpStatusCode.ServiceUnavailable);
            // Only a token already proven to be this tenant's is kept, and only until 30 s before it expires.
            Tokens[key] = (issued, DateTimeOffset.FromUnixTimeSeconds(ValidateTokenTenant(issued, tenantId)).AddSeconds(-30));
            return issued;
        }
    }

    private Task<HttpResponseMessage> PostTokenAsync(Uri endpoint, Dictionary<string, string> form, CancellationToken ct) =>
        http.SendAsync(new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new FormUrlEncodedContent(form) }, ct);

    private static async Task<bool> IsInvalidClientAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode is not (HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)) return false;
        try { return (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).TryGetProperty("error", out var error) && error.GetString() == "invalid_client"; }
        catch (JsonException) { return false; }
    }

    /// <summary>RFC 7523 client authentication: ES256, iss = sub = the client, a one-minute life and a fresh jti.</summary>
    internal static string ClientAssertion(ECDsa key, string clientId, string audience)
    {
        static string B64(byte[] value) => System.Buffers.Text.Base64Url.EncodeToString(value);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signed = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "ES256", typ = "JWT", kid = HospitalConnectionStore.Jwk(key)["kid"] }))
            + "." + B64(JsonSerializer.SerializeToUtf8Bytes(new { iss = clientId, sub = clientId, aud = audience, jti = Guid.NewGuid().ToString("N"), iat = now, exp = now + 60 }));
        return signed + "." + B64(key.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256));
    }

    // This is an additional routing guard on configured credentials, NOT signature validation.
    // The hospital verifies the signature, audience and issuer with Keycloak on every request.
    /// <returns>The token's expiry, in Unix seconds.</returns>
    internal static long ValidateTokenTenant(string token, Guid tenantId)
    {
        try
        {
            var segments = token.Split('.');
            if (segments.Length != 3) throw new FormatException();
            using var document = JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(segments[1]));
            var root = document.RootElement;
            if (!Guid.TryParse(root.GetProperty("tenant_id").GetString(), out var claimTenant) || claimTenant != tenantId
                || root.GetProperty("exp").GetInt64() <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 10)
                throw new FormatException();
            return root.GetProperty("exp").GetInt64();
        }
        catch (Exception e) when (e is FormatException or JsonException or KeyNotFoundException or InvalidOperationException or OverflowException)
        {
            throw new HospitalIntegrationException("hospital.token_tenant_or_expiry_invalid", HttpStatusCode.ServiceUnavailable);
        }
    }

    public static string? NormalizePhone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        // No suffix matching: ambiguous numbers need correction. 8 digits without «+» are a Salvadoran number written without its code, on
        // either side: an old contact (criterio 27) or an old Hospital phone (INV-2), read as 503 + digits like Rules.StoredPhone does.
        // With «+» the country is already there (INV-5: +290 2234 5 is Santa Elena).
        var digits = new string(value.Where(c => c is >= '0' and <= '9').ToArray());
        if (digits.Length is < 7 or > 15 || digits[0] == '0') return null;
        return digits.Length == 8 && !value.TrimStart().StartsWith('+') ? "503" + digits : digits;
    }

    private static void ValidateAppointment(Guid clinicianId, DateTimeOffset startsAt, int durationMinutes)
    {
        if (clinicianId == Guid.Empty || startsAt <= DateTimeOffset.UtcNow || durationMinutes is < 5 or > 480)
            throw new ArgumentException("A clinician, future start and valid duration are required.");
    }
}

public sealed class HospitalIntegrationException(string code, HttpStatusCode statusCode) : Exception(code)
{
    public string Code { get; } = code;
    public string DisplayMessage => Code switch
    {
        "commercial.quote_changed" => "Los precios o el convenio cambiaron en Hospital. Vuelva a cotizar y revise el total.",
        "commercial.customer_link_conflict" or "commercial.customer_company_conflict" => "El cliente o su empresa cambiaron en Hospital. Compruebe el vínculo y vuelva a cotizar.",
        "commercial.service_unavailable" or "commercial.company_unavailable" => "Un servicio o empresa ya no está disponible en Hospital. Actualice la cotización.",
        "commercial.idempotency_conflict" => "Esta compra ya tiene otro registro en Hospital. Revise su historial antes de continuar.",
        "commercial.invalid_purchase" or "commercial.invalid_input" or "commercial.invalid_lines" or "commercial.invalid_phone" => "Hospital rechazó los datos de la compra. Revise los servicios y el teléfono del contacto.",
        // CCJ-9 / defecto 13: a definitive refusal of the cash desk says what happened, never «revise la conexión».
        "commercial.cash_drawer_closed" => "Su caja de hoy está cerrada. Otra persona o el Administrador puede cobrar. No se registró ningún pago.",
        "commercial.invalid_payment_method" => "Elija el método de pago: efectivo, tarjeta o transferencia. No se registró ningún pago.",
        "commercial.payment_reference_required" => "Con tarjeta o transferencia, escriba la referencia del pago. No se registró ningún pago.",
        "hospital.customer_identity_mismatch" => "El cliente Hospital no coincide con el teléfono o expediente de este contacto.",
        "hospital.not_configured" => "Su cuenta del Hospital está reconocida. El administrador debe habilitar la agenda para este hospital desde la configuración de la plataforma.",
        "hospital.credentials_missing" or "hospital.token_request_failed" or "hospital.token_missing" or "hospital.token_tenant_or_expiry_invalid" => "No pudimos acceder a Hospital. Su cuenta sigue vinculada; pida al administrador que revise la conexión.",
        "hospital.not_guardian" => "Este teléfono no figura como tutor de ese paciente en Hospital.",
        "hospital.patient_is_minor" => "Es menor de edad: vincúlelo como dependiente de su tutor.",
        "hospital.patient_phone_mismatch" => "El teléfono del expediente no coincide con el contacto. Corrija los datos en Hospital antes de vincular.",
        "hospital.user_forbidden" => "Su usuario no tiene permiso para esto en Hospital.",
        "hospital.user_session_expiring" => "Su sesión está por vencer; recargue y vuelva a intentar.",
        "hospital.user_token_rejected" => "Hospital no aceptó su sesión. Recargue la página; si continúa, consulte al administrador.",
        "hospital.http_403" or "hospital.clinical_delivery_not_authorized" => "Su cuenta no tiene permiso para esta operación en Hospital. Consulte al administrador.",
        "hospital.http_404" or "hospital.prescription_unavailable" or "hospital.appointment_unavailable" => "No encontramos la cita o el documento en Hospital. Actualice la información y vuelva a intentar.",
        "scheduling.idempotency_key_reused" or "patient.idempotency_key_reused" => "Hospital ya tiene esta solicitud registrada con otros datos. Compruebe la agenda del paciente antes de repetirla.",
        "hospital.http_409" => "La información cambió en Hospital. Actualice la agenda antes de continuar.",
        "hospital.timeout" => "Hospital no respondió a tiempo. Compruebe la agenda antes de reintentar.",
        "documents.attachment_media_type_unsupported" => "Hospital no admite este tipo de archivo en el expediente.",
        "documents.attachment_file_too_large" or "whatsapp.media_too_large" => "El archivo es demasiado grande para el expediente.",
        "documents.attachment_file_empty" => "El archivo llegó vacío; pida al paciente que lo envíe de nuevo.",
        "documents.attachment_category_unknown" => "Hospital no reconoce esa categoría. Elija otra.",
        "documents.attachment_filename_required" => "Hospital necesita un nombre de archivo para guardarlo.",
        "documents.attachment_caller_kind_not_supported" => "Hospital sólo acepta este archivo de una persona con sesión iniciada. Recargue e inténtelo de nuevo.",
        "hospital.attachment_conflict" => "Hospital no pudo guardar el archivo porque el expediente cambió. Actualice y vuelva a intentar.",
        "whatsapp.media_unavailable" => "No se pudo obtener el archivo de WhatsApp; puede haber vencido. Pida al paciente que lo envíe de nuevo.",
        "hospital.patient_not_found" => "Hospital no encontró al paciente vinculado. Revise el vínculo del contacto.",
        "hospital.unavailable" => "Hospital no está disponible ahora. El archivo no se guardó; inténtelo más tarde.",
        "hospital.attachment_unconfirmed" => "Hospital no respondió a tiempo; el archivo pudo haberse guardado. Revise el expediente antes de reintentar.",
        _ => "No pudimos completar la operación en Hospital. Revise la conexión desde Mi hospital y vuelva a intentar."
    };
    public HttpStatusCode StatusCode { get; } = statusCode;
}

/// <param name="Guardians">MEN-1: the legal guardians Hospital has, each with their phone. <paramref name="GuardianRightsApply"/>: Hospital's answer,
/// on the clinic's day, to whether they still act for the patient; absent (an older Hospital) it is false and the guardian path stays closed.</param>
public sealed record HospitalPatient(Guid PatientId, string GivenNames, string FamilyNames, string? Phone, string? Email, bool PhoneNeedsReview = false,
    IReadOnlyList<HospitalGuardian>? Guardians = null, bool GuardianRightsApply = false, string? BirthDate = null)
{
    /// <summary>Set by <see cref="HospitalClient.GetVerifiedPatientAsync"/>: the phone was let through as a guardian's, not as the patient's own.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool VerifiedAsGuardian { get; init; }
    /// <summary>The first given name, the only name of a minor the chat ever says (INV-M2).</summary>
    public string FirstName => GivenNames.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
    public override string ToString() => $"HospitalPatient {PatientId}";
}
public sealed record HospitalGuardian(string? FullName, string? Relationship, string? Phone)
{
    public override string ToString() => "HospitalGuardian";
}
public sealed record HospitalAppointmentCreate(Guid PatientId, Guid ClinicianId, DateTimeOffset StartsAt,
    int DurationMinutes, string VisitKind,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? ServiceId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? ServiceVersion = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? ConfigurationVersion = null);
/// <summary>D5: a service of Hospital's catalogue at the version a read published (INV-SRV-1).</summary>
public sealed record ServiceChoice(Guid ServiceId, int ServiceVersion);
/// <summary>D5 (SRV-1): <c>bookingConfiguration</c> of a read with a service; null when the service has none.</summary>
public sealed record HospitalBookingConfiguration(Guid ServiceId, int ConfigurationVersion, int? SuggestedDurationMinutes, IReadOnlyList<JsonElement>? Resources);
public sealed record HospitalAppointmentCreated(Guid AppointmentId, string Status, bool Overlaps);
public sealed record HospitalAppointmentRow(Guid AppointmentId, Guid PatientId, string VisitKind, string Status);
public sealed record HospitalBookingOptions(string ClinicalDayFrom, string ClinicalDayTo, int MaxDaysPerQuery,
    string RollState, IReadOnlyList<HospitalProfessional> Professionals, HospitalBookingConfiguration? BookingConfiguration = null);
public sealed record HospitalProfessional(Guid ClinicianId, string ClinicianName, string PlaceName,
    int DefaultDurationMinutes, IReadOnlyList<HospitalBookingDay> Days);
public sealed record HospitalBookingDay(string ClinicalDay, string State, int TakenSlotCount,
    string? AbsenceReason, string? NextOpenDay, string UtcOffset, IReadOnlyList<HospitalSlot> Slots);
public sealed record HospitalSlot(string SlotId, DateTimeOffset StartsAt, int DurationMinutes,
    int TakenBy, bool Offered, string? Reason);
public sealed record HospitalPrescriptionPage(IReadOnlyList<Guid> PrescriptionIds, string? NextCursor);
public sealed record HospitalPrescription(Guid PrescriptionId, Guid PatientId, Guid EncounterId, string State,
    DateTimeOffset SignedAt, IReadOnlyList<JsonElement> Lines, bool ContentWithheld)
{
    public override string ToString() => $"HospitalPrescription {PrescriptionId} [{State}]";
}

/// <summary>What Recepción tells Hospital when an appointment is cancelled.</summary>
public sealed record AppointmentCancellation(string Reason, bool CancelledByPatient)
{
    /// <summary>Hospital's closed reason vocabulary. Only a patient's own request is
    /// attributed to the patient; every other reason is the hospital's cancellation.</summary>
    public static AppointmentCancellation From(string? reason) => reason switch
    {
        "patient-requested" => new(reason, true),
        "clinician-unavailable" or "clinic-closed" or "duplicate" or "other" => new(reason, false),
        _ => throw new ArgumentException("Indique el motivo de la cancelación."),
    };
}
