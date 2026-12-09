using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Recepcion;
using Recepcion.Integrations;
using Xunit;

/// <summary>D5 · SRV-4, SRV-6, SRV-8, SRV-9 (docs/agendar-por-servicio.md): the agent books the service the patient named, with Hospital's
/// duration and resources, and never a treatment chosen from symptoms. AgentRuntime.Run with a simulated model and Hospital.</summary>
public sealed class AgentServiceBookingTests : IAsyncLifetime
{
    readonly AgentHarness h = new();
    public async Task InitializeAsync() { await h.Start(message: "Hola"); await h.Link(); }
    public Task DisposeAsync() => h.DisposeAsync().AsTask();
    static readonly AgentHarness.Fake NoModel = new(_ => throw new InvalidOperationException("The model must not be consulted"));
    static readonly Guid Doctor = Guid.NewGuid(), Profi = Guid.NewGuid(), Cons = Guid.NewGuid();
    static readonly DateTimeOffset Nine = new(DateTime.UtcNow.Date.AddDays(3).AddHours(15), TimeSpan.Zero); // 09:00 in El Salvador
    static readonly string Day = TimeZoneInfo.ConvertTime(Nine, TimeZoneInfo.FindSystemTimeZoneById("America/El_Salvador")).ToString("yyyy-MM-dd");
    static readonly object[] Catalogue =
    [
        new { id = Cons, code = "DENT-CONS", name = "Consulta y valoración dental", kind = "consultation", price = 0m, currency = "USD", active = true, version = 2, discipline = "dentistry" },
        new { id = Profi, code = "DENT-PROFI", name = "Profilaxis (limpieza dental)", kind = "treatment", price = 0m, currency = "USD", active = true, version = 5, discipline = "dentistry" },
    ];
    readonly List<string> reads = [];
    readonly List<(string Path, string? Key, string Body)> writes = [];
    Func<HttpRequestMessage, HttpResponseMessage?>? refuse;
    object[] appointments = [];
    object[] grid = [Slot(Nine), Slot(Nine.AddMinutes(30)), Slot(Nine.AddMinutes(60)), Slot(Nine.AddMinutes(90), takenBy: 1, offered: false, reason: "taken")];
    static object Slot(DateTimeOffset start, int takenBy = 0, bool offered = true, string? reason = null) => new { slotId = start.ToString("HHmm"), startsAt = start, durationMinutes = 30, takenBy, offered, reason };
    object Options(Uri uri)
    {
        lock (reads) reads.Add(uri.Query);
        var service = System.Web.HttpUtility.ParseQueryString(uri.Query)["serviceId"];
        return new
        {
            clinicalDayFrom = "", clinicalDayTo = "", maxDaysPerQuery = 31, rollState = "open",
            bookingConfiguration = service is null ? null : (object)new { serviceId = Guid.Parse(service), configurationVersion = 7, suggestedDurationMinutes = 60, resources = new[] { new { resourceId = Guid.NewGuid(), name = "Sillón 1", active = true, version = 1 } } },
            professionals = new[] { new { clinicianId = Doctor, clinicianName = "Dra. Sintética", placeName = "", defaultDurationMinutes = 30, days = new[] { new { clinicalDay = Day, state = "open", takenSlotCount = 1, utcOffset = "-06:00", slots = grid } } } },
        };
    }
    AgentHarness.Fake Hospital()
    {
        var inner = new HttpMessageInvoker(h.Hospital(availability: (Func<Uri, object>)Options, services: Catalogue, appointments: appointments));
        return new(async request =>
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.StartsWith("/v1/agenda"))
            {
                var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync();
                lock (writes) writes.Add((request.RequestUri.AbsolutePath, request.Headers.TryGetValues("Idempotency-Key", out var k) ? k.Single() : null, body));
                if (refuse?.Invoke(request) is { } refusal) return refusal;
            }
            return await inner.SendAsync(request, CancellationToken.None);
        });
    }
    async Task Turn(HttpMessageHandler model) => await h.Runtime(model, h.Sender(), Hospital()).Run(h.Job, CancellationToken.None);
    Task Ask(string service) => Turn(h.Model(AgentHarness.ToolCall("hospital_services", new { words = "limpieza" }), AgentHarness.ToolCall("hospital_availability", new { date = Day, service }), AgentHarness.Reply("Estos son los horarios.")));
    List<(string Id, string Title)> Taps() => AgentHarness.Options(h.Interactive[^1]);
    static string Param(string query, string name) => System.Web.HttpUtility.ParseQueryString(query)[name] ?? "";

    // ---------------- SRV-8, SRV-2, SRV-3, SRV-5 ----------------
    [Fact]
    public async Task Named_service_reaches_the_tool_the_card_and_the_booking()
    {
        await h.Say("patient", "Quiero sacar cita para una limpieza dental la otra semana");
        await Ask("Profilaxis (limpieza dental)");

        Assert.Equal(["", "60"], reads.Select(q => Param(q, "durationMinutes"))); // read once more at the suggested duration
        Assert.All(reads, q => Assert.Equal((Profi.ToString("D"), "5"), (Param(q, "serviceId"), Param(q, "serviceVersion"))));
        var taps = Taps().Where(t => t.Id.StartsWith("CITA ")).Select(t => t.Id).ToList();
        Assert.Equal(2, taps.Count); // 09:00 and 09:30: 10:00 would need 10:30, which is taken
        Assert.All(taps, tap => Assert.Contains($" {Doctor:D} 60", tap));

        await h.Say("patient", taps[0]); await Turn(NoModel);
        var card = h.Sent[^1];
        Assert.Contains("*Servicio:* Profilaxis (limpieza dental) · 60 min", card);
        var proposal = Assert.Single(await h.Pending("proposal"));

        await h.Say("patient", "CONFIRMAR " + proposal.Code); await Turn(NoModel);

        var (path, key, body) = Assert.Single(writes);
        Assert.Equal(("/v1/agenda/resource-bookings", "agent:" + proposal.Id), (path, key));
        using var sent = JsonDocument.Parse(body);
        Assert.Equal((Profi, 5, 7, 60), (sent.RootElement.GetProperty("serviceId").GetGuid(), sent.RootElement.GetProperty("serviceVersion").GetInt32(), sent.RootElement.GetProperty("configurationVersion").GetInt32(), sent.RootElement.GetProperty("durationMinutes").GetInt32()));
    }

    // ---------------- SRV-4 ----------------
    [Fact]
    public async Task Resource_reserved_slot_is_never_listed()
    {
        grid = [Slot(Nine, offered: false, reason: "resource-reserved"), Slot(Nine.AddMinutes(30)), Slot(Nine.AddMinutes(60)), Slot(Nine.AddMinutes(90))];
        await h.Say("patient", "Quiero una limpieza dental");

        await Ask("Profilaxis (limpieza dental)");

        var local = TimeZoneInfo.ConvertTime(Nine, TimeZoneInfo.FindSystemTimeZoneById("America/El_Salvador"));
        Assert.DoesNotContain(Taps(), t => t.Id.StartsWith($"CITA {local:yyyy-MM-ddTHH:mm}"));
        Assert.Contains(Taps(), t => t.Id.StartsWith($"CITA {local.AddMinutes(30):yyyy-MM-ddTHH:mm}"));
        Assert.Empty(writes);
    }

    // ---------------- SRV-8 (tampering), SRV-9 ----------------
    [Theory]
    [InlineData("Ortodoncia: colocación de aparatos")]   // never shown to this conversation
    [InlineData("DENT-PROFI")]                           // a code: the model is never shown one, and a patient's word is not a service
    [InlineData("00000000-0000-0000-0000-000000000001")] // an id written by someone
    public async Task A_service_this_conversation_was_not_shown_reads_nothing(string service)
    {
        await h.Say("patient", "Quiero ortodoncia, colocación de aparatos");
        await Ask(service);
        Assert.DoesNotContain(reads, q => q.Contains("serviceId"));
        Assert.Empty(writes); Assert.Empty(await h.Pending("proposal"));
    }
    [Fact]
    public async Task Symptoms_never_book_a_treatment_but_may_book_the_assessment()
    {
        await h.Say("patient", "Desde ayer me duele mucho una muela, ¿me pueden atender?");
        await Ask("Profilaxis (limpieza dental)");
        Assert.DoesNotContain(reads, q => q.Contains("serviceId"));

        await h.Say("patient", "Desde ayer me duele mucho una muela, ¿me pueden atender?");
        await Ask("Consulta y valoración dental");
        Assert.Contains(reads, q => Param(q, "serviceId") == Cons.ToString("D"));
    }

    // ---------------- SRV-6 ----------------
    [Theory]
    [InlineData("scheduling.resource_conflict", "Ese horario se acaba de ocupar")]
    [InlineData("scheduling.configuration_changed", "Ese horario se acaba de ocupar")]
    [InlineData("scheduling.service_inactive", "Ese servicio no se puede agendar por aquí ahora")]
    public async Task Service_refusals_by_code(string code, string said)
    {
        await h.Say("patient", "Quiero una limpieza dental");
        await Ask("Profilaxis (limpieza dental)");
        await h.Say("patient", Taps().First(t => t.Id.StartsWith("CITA ")).Id); await Turn(NoModel);
        var proposal = Assert.Single(await h.Pending("proposal"));
        refuse = r => r.RequestUri!.AbsolutePath == "/v1/agenda/resource-bookings" ? new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent(JsonSerializer.Serialize(new { title = "x", status = 409, code }), Encoding.UTF8, "application/problem+json") } : null;
        var before = reads.Count;

        await h.Say("patient", "CONFIRMAR " + proposal.Code); await Turn(NoModel);

        Assert.Single(writes); // never retried
        Assert.Contains(said, h.Sent[^1]);
        if (code != "scheduling.service_inactive") Assert.Contains(reads.Skip(before), q => Param(q, "serviceId") == Profi.ToString("D")); // the new list is the service's
        Assert.False(await h.Db.Activities.AnyAsync(a => a.ConversationId == h.Conversation.Id && a.Kind == "appointment"));
    }

    // ---------------- SRV-7 in the agent (review of round 1, Important) ----------------
    /// <summary>«Cambiar fecha» on an appointment with a service: the hours are its service's at its current duration, and the move keeps that
    /// duration. With the grid's 30 minutes, Hospital would shorten a 60-minute cleaning and free its chair for the second half (INV-SRV-3).</summary>
    [Fact]
    public async Task Moving_an_appointment_with_a_service_reads_its_service_and_keeps_its_duration()
    {
        var appointment = Guid.NewGuid();
        appointments = [new { appointmentId = appointment, clinicianId = Doctor, clinicianName = "Dra. Sintética", scheduledStart = Nine.AddDays(2), durationMinutes = 60, status = "booked",
            service = new { serviceId = Profi, serviceVersion = 5, code = "DENT-PROFI", name = "Profilaxis (limpieza dental)", discipline = "dentistry", schemaVersion = 1 },
            resourceReservation = new { schemaVersion = 1, configurationVersion = 7, suggestedDurationMinutes = 60, resources = new[] { new { resourceId = Guid.NewGuid(), name = "Sillón 1", version = 1 } } } }];

        await h.Say("patient", $"MOVER {appointment}"); await Turn(NoModel);

        Assert.NotEmpty(reads);
        Assert.All(reads, q => Assert.Equal((Profi.ToString("D"), "5", "60"), (Param(q, "serviceId"), Param(q, "serviceVersion"), Param(q, "durationMinutes"))));
        var taps = Taps().Where(t => t.Id.StartsWith("MOVER ")).Select(t => t.Id).ToList();
        Assert.Equal(2, taps.Count); // 09:00 and 09:30 cover an hour; 10:00 would need 10:30, which is taken
        Assert.All(taps, tap => Assert.Contains($" {Doctor:D} 60", tap));

        await h.Say("patient", taps[0]); await Turn(NoModel);
        Assert.Contains("*Servicio:* Profilaxis (limpieza dental) · 60 min", h.Sent[^1]);
        var proposal = Assert.Single(await h.Pending("proposal"));

        await h.Say("patient", "CONFIRMAR " + proposal.Code); await Turn(NoModel);

        var (path, _, body) = Assert.Single(writes);
        Assert.Equal($"/v1/agenda/{appointment}/reschedule", path);
        Assert.Equal(60, JsonDocument.Parse(body).RootElement.GetProperty("durationMinutes").GetInt32());
        Assert.Equal(Profi.ToString("D"), Param(reads[^1], "serviceId")); // the hour was checked again for the service before the move
    }
}
