using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Recepcion;
using Recepcion.Integrations;
using Xunit;

/// <summary>D5 · SRV (docs/agendar-por-servicio.md): Recepción reads, checks and books with Hospital's service and its resources. The real
/// HospitalClient over a double that records path, query, headers and body; the desk through the handler MapHospital registers.</summary>
public sealed class ServiceBookingTests : IAsyncLifetime
{
    readonly AgentHarness h = new();
    public async Task InitializeAsync() { await h.Start(); await h.Link(); }
    public Task DisposeAsync() => h.DisposeAsync().AsTask();
    static readonly Guid Doctor = Guid.NewGuid(), Service = Guid.NewGuid();
    static readonly DateTimeOffset Day = new(DateTime.UtcNow.Date.AddDays(4).AddHours(15), TimeSpan.Zero); // 09:00 in El Salvador
    static readonly ServiceChoice Profi = new(Service, 3);

    readonly List<(string Method, string Path, string Query, string? Key, string Body)> calls = [];
    static object Slot(DateTimeOffset start, int minutes = 30, int takenBy = 0, bool offered = true, string? reason = null) => new { slotId = start.ToString("HHmm"), startsAt = start, durationMinutes = minutes, takenBy, offered, reason };
    static object Options(object[] slots, object? configuration = null) => new
    {
        clinicalDayFrom = "", clinicalDayTo = "", maxDaysPerQuery = 31, rollState = "open", bookingConfiguration = configuration,
        professionals = new[] { new { clinicianId = Doctor, clinicianName = "Dra. Sintética", placeName = "", defaultDurationMinutes = 30, days = new[] { new { clinicalDay = "", state = "open", takenSlotCount = 0, utcOffset = "-06:00", slots } } } },
    };
    static object Configuration(int version = 4, int? suggested = 60, Guid? service = null, object[]? resources = null) => new { serviceId = service ?? Service, configurationVersion = version, suggestedDurationMinutes = suggested, resources = resources ?? [new { resourceId = Guid.NewGuid(), name = "Sillón 1", active = true, version = 1 }] };
    AgentHarness.Fake Hospital(Func<string, object> availability, Func<HttpRequestMessage, HttpResponseMessage?>? write = null, object[]? rows = null) => new(async request =>
    {
        var path = request.RequestUri!.AbsolutePath;
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync();
        lock (calls) calls.Add((request.Method.Method, path, request.RequestUri.Query, request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null, body));
        if (path.StartsWith("/v1/patients/")) return AgentHarness.Json(new { patientId = h.Contact.PatientId, givenNames = "Paciente", familyNames = "Sintético", phone = h.Contact.Phone });
        if (path == "/v1/agenda/booking-options") return AgentHarness.Json(availability(request.RequestUri.Query));
        if (path.StartsWith("/v1/agenda/patients/") && path.EndsWith("/earlier")) return AgentHarness.Json(new { exists = true });
        if (path.StartsWith("/v1/agenda/patients/")) return AgentHarness.Json(new { rows = rows ?? [] });
        if (request.Method == HttpMethod.Get && Guid.TryParse(path["/v1/agenda/".Length..], out var one)) return AgentHarness.Json(new { appointmentId = one, patientId = h.Contact.PatientId, visitKind = "follow-up", status = "booked" });
        if (request.Method == HttpMethod.Post && write?.Invoke(request) is { } answer) return answer;
        if (request.Method == HttpMethod.Post && path.EndsWith("/reschedule")) return new HttpResponseMessage(HttpStatusCode.NoContent);
        if (request.Method == HttpMethod.Post) return AgentHarness.Json(new { appointmentId = Guid.NewGuid(), status = "booked", overlaps = false });
        throw new InvalidOperationException("Unexpected Hospital request " + path);
    });
    HospitalClient Client(HttpMessageHandler hospital) => h.Client(hospital);
    static string Param(string query, string name) => System.Web.HttpUtility.ParseQueryString(query)[name] ?? "";

    // ---------------- SRV-1 ----------------
    [Fact]
    public async Task Availability_sends_service_and_reads_its_configuration()
    {
        var options = await Client(Hospital(_ => Options([Slot(Day)], Configuration()))).GetAvailabilityAsync(h.Scope.Id, DateOnly.FromDateTime(Day.UtcDateTime), DateOnly.FromDateTime(Day.UtcDateTime), Doctor, default, Profi, 60);

        var query = Assert.Single(calls).Query;
        Assert.Equal((Service.ToString("D"), "3", "60", Doctor.ToString("D")), (Param(query, "serviceId"), Param(query, "serviceVersion"), Param(query, "durationMinutes"), Param(query, "clinicianId")));
        Assert.Equal((4, 60), (options.BookingConfiguration!.ConfigurationVersion, options.BookingConfiguration.SuggestedDurationMinutes));
    }
    public static TheoryData<string> Incoherent() => ["negative version", "version 0 with a suggestion", "version 0 with resources", "suggestion of 7", "suggestion of 300", "another service", "no resources list"];
    [Theory]
    [MemberData(nameof(Incoherent))]
    public async Task Availability_fails_closed_on_an_incoherent_configuration(string which)
    {
        object configuration = which switch
        {
            "negative version" => Configuration(-1),
            "version 0 with a suggestion" => Configuration(0, 30, resources: []),
            "version 0 with resources" => Configuration(0, null),
            "suggestion of 7" => Configuration(suggested: 7),
            "suggestion of 300" => Configuration(suggested: 300),
            "another service" => Configuration(service: Guid.NewGuid()),
            _ => new { serviceId = Service, configurationVersion = 2, suggestedDurationMinutes = 60 },
        };
        var error = await Assert.ThrowsAsync<HospitalIntegrationException>(() => Client(Hospital(_ => Options([Slot(Day)], configuration))).GetAvailabilityAsync(h.Scope.Id, DateOnly.FromDateTime(Day.UtcDateTime), DateOnly.FromDateTime(Day.UtcDateTime), Doctor, default, Profi));
        Assert.Equal("hospital.invalid_response", error.Code);
    }
    [Fact]
    public async Task A_service_without_configuration_and_a_read_without_service_are_as_before()
    {
        var client = Client(Hospital(_ => Options([Slot(Day)])));
        Assert.Null((await client.GetAvailabilityAsync(h.Scope.Id, DateOnly.FromDateTime(Day.UtcDateTime), DateOnly.FromDateTime(Day.UtcDateTime), Doctor, default, Profi)).BookingConfiguration);
        await client.GetAvailabilityAsync(h.Scope.Id, DateOnly.FromDateTime(Day.UtcDateTime), DateOnly.FromDateTime(Day.UtcDateTime), Doctor);
        Assert.DoesNotContain("serviceId", calls[^1].Query);
    }

    // ---------------- SRV-2 ----------------
    [Fact]
    public async Task Suggested_duration_rereads_once()
    {
        var hospital = Hospital(query => Param(query, "durationMinutes") == "60"
            ? Options([Slot(Day.AddHours(1), reason: null)], Configuration())
            : Options([Slot(Day), Slot(Day.AddMinutes(30))], Configuration()));

        var (options, duration) = await Client(hospital).GetServiceAvailabilityAsync(h.Scope.Id, DateOnly.FromDateTime(Day.UtcDateTime), DateOnly.FromDateTime(Day.UtcDateTime), Doctor, Profi);

        Assert.Equal(["", "60"], calls.Select(c => Param(c.Query, "durationMinutes")));
        Assert.Equal(60, duration);
        Assert.Equal([Day.AddHours(1)], options.Professionals.Single().Days.Single().Slots.Select(s => s.StartsAt)); // the list offered is the second read's
    }
    [Fact]
    public async Task A_known_duration_is_asked_for_at_once()
    {
        await Client(Hospital(_ => Options([Slot(Day, 60)], Configuration()))).GetServiceAvailabilityAsync(h.Scope.Id, DateOnly.FromDateTime(Day.UtcDateTime), DateOnly.FromDateTime(Day.UtcDateTime), Doctor, Profi, 60);
        Assert.Equal(["60"], calls.Select(c => Param(c.Query, "durationMinutes")));
    }

    // ---------------- SRV-3 ----------------
    [Theory]
    [InlineData("09:00 and 09:30 free", true)]
    [InlineData("09:30 taken", false)]
    [InlineData("09:30 agenda-block", false)]
    [InlineData("09:00 resource-reserved", false)]
    [InlineData("09:30 resource-reserved", true)]
    [InlineData("09:30 missing", false)]
    [InlineData("a gap between them", false)]
    [InlineData("15-minute grid", true)]
    public async Task Consecutive_slots_rule(string grid, bool available)
    {
        object[] slots = grid switch
        {
            "09:30 taken" => [Slot(Day), Slot(Day.AddMinutes(30), takenBy: 1, offered: false, reason: "taken")],
            "09:30 agenda-block" => [Slot(Day), Slot(Day.AddMinutes(30), offered: false, reason: "agenda-block")],
            "09:00 resource-reserved" => [Slot(Day, offered: false, reason: "resource-reserved"), Slot(Day.AddMinutes(30))],
            "09:30 resource-reserved" => [Slot(Day), Slot(Day.AddMinutes(30), offered: false, reason: "resource-reserved")],
            "09:30 missing" => [Slot(Day)],
            "a gap between them" => [Slot(Day, 20), Slot(Day.AddMinutes(30))],
            "15-minute grid" => [Slot(Day, 15), Slot(Day.AddMinutes(15), 15), Slot(Day.AddMinutes(30), 15), Slot(Day.AddMinutes(45), 15)],
            _ => [Slot(Day), Slot(Day.AddMinutes(30))],
        };
        var free = await Client(Hospital(_ => Options(slots, Configuration()))).IsSlotAvailableAsync(h.Scope.Id, Doctor, Day, 60, "America/El_Salvador", default, Profi);
        Assert.Equal(available, free);
        Assert.Equal("60", Param(Assert.Single(calls).Query, "durationMinutes")); // Hospital checked the resources for the whole interval
    }
    [Theory]
    [InlineData(30, true)]
    [InlineData(60, false)] // without a service the rule of today: the slot itself must be as long
    public async Task Without_a_service_the_rule_is_unchanged(int minutes, bool available) =>
        Assert.Equal(available, await Client(Hospital(_ => Options([Slot(Day), Slot(Day.AddMinutes(30))]))).IsSlotAvailableAsync(h.Scope.Id, Doctor, Day, minutes, "America/El_Salvador"));

    // ---------------- SRV-5, SRV-6 (desk) ----------------
    HttpContext Staff(string key)
    {
        var token = "e30." + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { tenant_id = h.Scope.Id, sub = "staff-1", exp = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds() })).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".synthetic";
        var ctx = new DefaultHttpContext(); ctx.Request.Headers.Authorization = "Bearer " + token; ctx.Request.Headers["Idempotency-Key"] = key; return ctx;
    }
    Task<IResult> Desk(HttpMessageHandler hospital, string key, string action = "create", Guid? service = null, int? version = null, int? configuration = null, int minutes = 60, Guid? appointment = null) =>
        HospitalEndpoints.ChangeAppointment(new AppointmentInput(h.Contact.Id, action, appointment, Doctor, Day, minutes, VisitKind: action == "create" ? "follow-up" : null, ServiceId: service, ServiceVersion: version, ConfigurationVersion: configuration),
            Staff(key), h.Db, h.Client(hospital), h.Scope, new CurrentUser { Subject = "staff-1", Name = "Recepción Sintética", Role = "agent" });
    [Theory]
    [InlineData("with configuration", "/v1/agenda/resource-bookings")]
    [InlineData("configuration 0", "/v1/agenda/resource-bookings")]
    [InlineData("service without configuration", "/v1/agenda/service-bookings")]
    [InlineData("no service", "/v1/agenda")]
    public async Task Service_booking_route_body_and_key(string which, string route)
    {
        var key = Guid.NewGuid().ToString();
        var (service, version, configuration, minutes) = which switch
        {
            "with configuration" => ((Guid?)Service, (int?)3, (int?)4, 60),
            "configuration 0" => (Service, 3, 0, 30),
            "service without configuration" => (Service, 3, null, 30),
            _ => (null, null, null, 30),
        };
        var slots = new[] { Slot(Day), Slot(Day.AddMinutes(30)) };

        await Desk(Hospital(_ => Options(slots, configuration is null ? null : Configuration(configuration.Value, configuration == 0 ? null : 60, resources: configuration == 0 ? [] : null))), key, service: service, version: version, configuration: configuration, minutes: minutes);

        var create = Assert.Single(calls, c => c.Method == "POST");
        Assert.Equal((route, "staff:" + key), (create.Path, create.Key));
        using var body = JsonDocument.Parse(create.Body);
        var fields = body.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet();
        if (service is null) Assert.DoesNotContain("serviceId", fields); // exactly as before: no service fields at all
        else Assert.Equal((Service, 3), (body.RootElement.GetProperty("serviceId").GetGuid(), body.RootElement.GetProperty("serviceVersion").GetInt32()));
        if (configuration is null) Assert.DoesNotContain("configurationVersion", fields);
        else Assert.Equal(configuration, body.RootElement.GetProperty("configurationVersion").GetInt32());
        Assert.Equal(minutes, body.RootElement.GetProperty("durationMinutes").GetInt32());
    }
    [Theory]
    [InlineData("scheduling.resource_conflict", 409)]
    [InlineData("scheduling.resource_unavailable", 409)]
    [InlineData("scheduling.configuration_changed", 409)]
    [InlineData("scheduling.configuration_required", 409)]
    [InlineData("scheduling.service_changed", 409)]
    [InlineData("scheduling.service_inactive", 409)]
    [InlineData("scheduling.specialty_unavailable", 409)]
    [InlineData("scheduling.clinician_service_ineligible", 400)]
    public async Task Service_refusals_by_code(string code, int status)
    {
        var key = Guid.NewGuid().ToString();
        var hospital = Hospital(_ => Options([Slot(Day), Slot(Day.AddMinutes(30))], Configuration()),
            write: r => r.RequestUri!.AbsolutePath == "/v1/agenda/resource-bookings" ? new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(JsonSerializer.Serialize(new { title = "x", status, code }), Encoding.UTF8, "application/problem+json") } : null);

        var result = await Desk(hospital, key, service: Service, version: 3, configuration: 4);

        Assert.Equal(409, ((IStatusCodeHttpResult)result).StatusCode);
        Assert.Equal(HospitalEndpoints.ServiceRefusal(code), JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value).GetProperty("title").GetString());
        Assert.Single(calls, c => c.Method == "POST");
        Assert.False(await h.Db.Receipts.AnyAsync(r => r.Key == "appointment:" + key)); // nothing was applied: the key is free for another slot
    }

    // ---------------- SRV-7 ----------------
    [Fact]
    public async Task Reschedule_reads_with_the_appointments_service_and_moves_as_before()
    {
        var appointment = Guid.NewGuid();
        await Desk(Hospital(_ => Options([Slot(Day), Slot(Day.AddMinutes(30))], Configuration())), Guid.NewGuid().ToString(), "reschedule", Service, 3, minutes: 60, appointment: appointment);

        var read = Assert.Single(calls, c => c.Path == "/v1/agenda/booking-options");
        Assert.Equal((Service.ToString("D"), "3", "60"), (Param(read.Query, "serviceId"), Param(read.Query, "serviceVersion"), Param(read.Query, "durationMinutes")));
        var move = Assert.Single(calls, c => c.Method == "POST");
        Assert.Equal($"/v1/agenda/{appointment}/reschedule", move.Path);
        Assert.Equal(["clinicianId", "durationMinutes", "startsAt"], JsonDocument.Parse(move.Body).RootElement.EnumerateObject().Select(p => p.Name).Order());
    }

    // ---------------- SRV-11 ----------------
    [Fact]
    public async Task Service_name_shown_never_the_resource()
    {
        var row = new { appointmentId = Guid.NewGuid(), scheduledStart = Day, durationMinutes = 60, clinicianId = Doctor, clinicianName = "Dra. Sintética", status = "booked", noticeState = (string?)null,
            service = new { serviceId = Service, serviceVersion = 3, code = "DENT-PROFI", name = "Profilaxis (limpieza dental)", discipline = "dentistry", schemaVersion = 1 },
            resourceReservation = new { schemaVersion = 1, configurationVersion = 4, suggestedDurationMinutes = 60, resources = new[] { new { resourceId = Guid.NewGuid(), name = "Sillón Azul", version = 1 } } } };

        var shown = (await Client(Hospital(_ => throw new InvalidOperationException(), rows: [row])).GetPatientAppointmentsAsync(h.Scope.Id, h.Contact.PatientId!.Value, h.Contact.Phone, DateOnly.FromDateTime(Day.UtcDateTime))).GetRawText();

        Assert.Contains("Profilaxis (limpieza dental)", shown);
        Assert.DoesNotContain("Sillón", shown);
    }
}
