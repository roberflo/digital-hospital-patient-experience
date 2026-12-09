using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Recepcion.Integrations;
using Xunit;

/// <summary>docs/agent-menores.md MEN-2: the guardian path lives in the one identity gate, opens only the appointment routes, and fails closed
/// on anything Hospital does not say. Synthetic people only.</summary>
public sealed class GuardianVerificationTests
{
    const string Guardian = "50370000002";
    static readonly Guid Tenant = Guid.NewGuid();
    readonly Guid minor = Guid.NewGuid();
    readonly List<string> calls = [];

    HospitalClient Client(object patient) => new(new HttpClient(new AgentHarness.Fake(request =>
    {
        var path = request.RequestUri!.AbsolutePath; calls.Add(path);
        if (path == $"/v1/patients/{minor}") return Task.FromResult(AgentHarness.Json(patient));
        if (path.StartsWith("/v1/agenda/patients/")) return Task.FromResult(AgentHarness.Json(new { rows = Array.Empty<object>() }));
        if (path == "/v1/agenda" && request.Method == HttpMethod.Post) return Task.FromResult(AgentHarness.Json(new { appointmentId = Guid.NewGuid(), status = "booked", overlaps = false }));
        if (path.Contains("/prescriptions")) return Task.FromResult(AgentHarness.Json(new { prescriptionIds = Array.Empty<Guid>(), nextCursor = (string?)null }));
        throw new InvalidOperationException("Unexpected Hospital route " + path);
    })), Config());

    static IConfiguration Config()
    {
        var token = "e30." + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { tenant_id = Tenant, exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds() })).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".synthetic";
        return new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [$"Hospital:Tenants:{Tenant}:BaseUrl"] = "https://hospital.example.invalid/", [$"Hospital:Tenants:{Tenant}:AccessToken"] = token, [$"Hospital:Tenants:{Tenant}:AllowClinicalDelivery"] = "true", [$"Hospital:Tenants:{Tenant}:UseReceptionBridge"] = "true" }).Build();
    }
    object Minor(bool rights = true, string? guardianPhone = "+" + Guardian) => new { patientId = minor, givenNames = "Luis Sintético", familyNames = "Prueba", phone = (string?)null, guardianRightsApply = rights, guardians = guardianPhone is null ? Array.Empty<object>() : new object[] { new { fullName = "Marta Sintética", relationship = "madre", phone = guardianPhone } } };

    [Theory]
    [InlineData("+" + Guardian)]   // Hospital writes it in E.164
    [InlineData("70000002")]       // or as an old 8-digit Salvadoran number
    public async Task ACurrentGuardiansPhoneIsLetThroughAsTheGuardian(string written)
    {
        var verified = await Client(Minor(guardianPhone: written)).GetVerifiedPatientAsync(Tenant, minor, Guardian, allowGuardian: true);
        Assert.True(verified.VerifiedAsGuardian);
    }

    public static TheoryData<string> Refused => new() { "eighteen", "other-phone", "no-guardians", "old-hospital" };
    [Theory]
    [MemberData(nameof(Refused))]
    public async Task AnythingButACurrentGuardianIsRefused(string scenario)
    {
        object patient = scenario switch
        {
            "eighteen" => Minor(rights: false),
            "other-phone" => Minor(guardianPhone: "+50370000009"),
            "no-guardians" => Minor(guardianPhone: null),
            _ => new { patientId = minor, givenNames = "Luis Sintético", familyNames = "Prueba", phone = (string?)null } // a Hospital without MEN-1
        };
        var error = await Assert.ThrowsAsync<HospitalIntegrationException>(() => Client(patient).GetVerifiedPatientAsync(Tenant, minor, Guardian, allowGuardian: true));
        Assert.Equal("hospital.patient_phone_mismatch", error.Code);
    }

    [Fact]
    public async Task WithoutTheGuardianPathTheGateIsTheOneOfToday()
    {
        var error = await Assert.ThrowsAsync<HospitalIntegrationException>(() => Client(Minor()).GetVerifiedPatientAsync(Tenant, minor, Guardian));
        Assert.Equal("hospital.patient_phone_mismatch", error.Code);
    }

    [Fact]
    public async Task AChildsPrescriptionsNeverReachTheGuardiansPhone()
    {
        var client = Client(Minor());
        var error = await Assert.ThrowsAsync<HospitalIntegrationException>(() => client.ListIssuedPrescriptionsAsync(Tenant, minor, Guardian));
        Assert.Equal("hospital.patient_phone_mismatch", error.Code);
        await Assert.ThrowsAsync<HospitalIntegrationException>(() => client.GetLatestIssuedPrescriptionIdAsync(Tenant, minor, Guardian));
        Assert.DoesNotContain(calls, path => path.Contains("/prescriptions"));
    }

    [Fact]
    public async Task TheGuardianBooksAndListsTheChildsAppointments()
    {
        var client = Client(Minor());
        await client.GetPatientAppointmentRangeAsync(Tenant, minor, Guardian, DateOnly.FromDateTime(DateTime.UtcNow), DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)));
        var created = await client.CreateAppointmentAsync(Tenant, Guardian, new HospitalAppointmentCreate(minor, Guid.NewGuid(), DateTimeOffset.UtcNow.AddDays(2), 30, "first-visit"), "agent:synthetic");
        Assert.NotEqual(Guid.Empty, created.AppointmentId);
        Assert.Contains("/v1/agenda", calls);
    }
}
