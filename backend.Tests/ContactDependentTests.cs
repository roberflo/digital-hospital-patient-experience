using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Recepcion;
using Recepcion.Integrations;
using Xunit;

/// <summary>docs/agent-menores.md MEN-3…MEN-5, MEN-21: the dependents table keeps only ids, origin and dates; the team links a child only when
/// Hospital says this contact's phone is a current guardian's; a minor is never linked as the holder of a contact. Synthetic people only.</summary>
public sealed class ContactDependentTests : IAsyncLifetime
{
    readonly AgentHarness h = new();
    public Task InitializeAsync() => h.Start();
    public Task DisposeAsync() => h.DisposeAsync().AsTask();
    readonly CurrentUser staff = new() { Subject = "recepcion-sintetica", Name = "Recepción Sintética", Role = "agent" };

    string Token() => "e30." + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { tenant_id = h.Scope.Id, exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds() })).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".synthetic";
    /// <summary>Hospital answers every child as a minor whose guardian has <paramref name="guardianPhone"/>, with rights while <paramref name="rights"/>.</summary>
    AgentHarness.Fake Hospital(string? guardianPhone, bool rights = true, string? ownPhone = null) => new(request =>
    {
        var id = request.RequestUri!.AbsolutePath["/v1/patients/".Length..];
        return Task.FromResult(AgentHarness.Json(new { patientId = Guid.Parse(id), givenNames = "Luis Sintético", familyNames = "Prueba", birthDate = "2015-05-03", phone = ownPhone, guardianRightsApply = rights, guardians = new[] { new { fullName = "Marta Sintética", relationship = "madre", phone = guardianPhone ?? "+50379999999" } } }));
    });
    DependentService Service(HttpMessageHandler hospital) => new(h.Db, h.Scope, h.Client(hospital), new ConversationService(h.Db, h.Scope, new KapsoClient(new HttpClient(h.Sender()), h.Config())));

    [Fact]
    public async Task TheTableKeepsOnlyIdsOriginAndDates()
    {
        var connection = h.Db.Database.GetDbConnection(); await connection.OpenAsync();
        await using var command = connection.CreateCommand(); command.CommandText = "SELECT column_name FROM information_schema.columns WHERE table_name = 'ContactDependents' ORDER BY column_name";
        var columns = new List<string>(); await using (var reader = await command.ExecuteReaderAsync()) while (await reader.ReadAsync()) columns.Add(reader.GetString(0));
        Assert.Equal(["ContactId", "Id", "LinkedAt", "LinkedBy", "PatientId", "Source", "TenantId"], columns); // INV-M4: no name, no age
        Assert.False(h.Db.Database.HasPendingModelChanges()); // the migration is the model
    }

    [Fact]
    public async Task OneLinkPerContactAndChildAndNoneAcrossHospitals()
    {
        var child = Guid.NewGuid();
        h.Db.ContactDependents.Add(new ContactDependent { TenantId = h.Scope.Id, ContactId = h.Contact.Id, PatientId = child }); await h.Db.SaveChangesAsync();
        await using (var twice = h.NewContext())
        {
            twice.ContactDependents.Add(new ContactDependent { TenantId = h.Scope.Id, ContactId = h.Contact.Id, PatientId = child });
            await Assert.ThrowsAsync<DbUpdateException>(() => twice.SaveChangesAsync());
        }
        await using var other = h.NewDb(new TenantScope { Id = Guid.NewGuid() });
        Assert.Empty(await other.ContactDependents.ToListAsync()); // the tenant filter, as every CrmDb table
    }

    [Fact]
    public async Task TheTeamLinksAChildOnlyWhenHospitalSaysThisPhoneIsACurrentGuardian()
    {
        var child = Guid.NewGuid();
        var refused = await Assert.ThrowsAsync<HospitalIntegrationException>(() => Service(Hospital("+50370000009")).Link(h.Contact, child, staff));
        Assert.Equal(("hospital.not_guardian", HttpStatusCode.Conflict), (refused.Code, refused.StatusCode));
        Assert.Equal("Este teléfono no figura como tutor de ese paciente en Hospital.", refused.DisplayMessage);
        await Assert.ThrowsAsync<HospitalIntegrationException>(() => Service(Hospital("+" + h.Contact.Phone, rights: false)).Link(h.Contact, child, staff)); // turned 18
        Assert.Empty(await h.Db.ContactDependents.ToListAsync());

        var linked = await Service(Hospital("+" + h.Contact.Phone)).Link(h.Contact, child, staff);
        Assert.Equal(("staff", staff.Subject, child), (linked.Source, linked.LinkedBy, linked.PatientId));
        Assert.Contains(await h.Db.Audits.ToListAsync(), a => a.Action == "dependent.linked" && a.Resource == h.Contact.Id.ToString());

        Assert.True(await Service(Hospital(null)).Unlink(h.Contact, child, staff));
        Assert.Empty(await h.Db.ContactDependents.ToListAsync());
        Assert.Contains(await h.Db.Audits.ToListAsync(), a => a.Action == "dependent.unlinked");
    }

    [Fact]
    public async Task AContactActsForAtMostEightChildren()
    {
        var service = Service(Hospital("+" + h.Contact.Phone));
        for (var i = 0; i < ContactDependent.Max; i++) await service.Link(h.Contact, Guid.NewGuid(), staff);
        var ninth = await Assert.ThrowsAsync<ArgumentException>(() => service.Link(h.Contact, Guid.NewGuid(), staff));
        Assert.Contains("8 dependientes", ninth.Message);
        Assert.Equal(ContactDependent.Max, await h.Db.ContactDependents.CountAsync());
    }

    [Fact]
    public async Task TheContactCardReadsEachChildFromHospital()
    {
        var child = Guid.NewGuid();
        await Service(Hospital("+" + h.Contact.Phone)).Link(h.Contact, child, staff);
        var view = Assert.Single(await Service(Hospital("+" + h.Contact.Phone, rights: false)).AsUser(Token()).List(h.Contact));
        Assert.Equal((child, "Luis", "2015-05-03", (bool?)false), (view.PatientId, view.FirstName, view.BirthDate, view.GuardianRightsApply)); // «Cumplió 18»: still listed
    }

    [Fact]
    public async Task AMinorIsNeverLinkedAsTheHolderOfAContact()
    {
        // MEN-5: the minor's own phone is this contact's, so the old link would have passed and opened their prescriptions here.
        var hospital = Hospital("+50370000009", rights: true, ownPhone: "+" + h.Contact.Phone);
        var commercial = new CommercialService(h.Db, h.Scope, h.Client(hospital), new ConversationService(h.Db, h.Scope, new KapsoClient(new HttpClient(h.Sender()), h.Config())));
        var refused = await Assert.ThrowsAsync<HospitalIntegrationException>(() => commercial.LinkPatient(h.Contact, Guid.NewGuid(), staff));
        Assert.Equal(("hospital.patient_is_minor", HttpStatusCode.Conflict), (refused.Code, refused.StatusCode));
        Assert.Equal("Es menor de edad: vincúlelo como dependiente de su tutor.", refused.DisplayMessage);
        Assert.Null((await h.NewContext().Contacts.SingleAsync(c => c.Id == h.Contact.Id)).PatientId);
    }
}
