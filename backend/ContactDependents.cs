using System.Net;
using Microsoft.EntityFrameworkCore;
using Recepcion.Integrations;
namespace Recepcion;

/// <summary>The minors a contact acts for (docs/agent-menores.md MEN-3…MEN-6), as the team links and reads them. Whether the contact's phone is a
/// current guardian is Hospital's answer on every link (MEN-2); what the CRM shows of each minor is read from Hospital, never kept here (INV-M4).</summary>
public sealed class DependentService(CrmDb db, TenantScope scope, HospitalClient hospital, ConversationService locks)
{
    public DependentService AsUser(string bearer) => new(db, scope, hospital.AsUser(bearer), locks);

    /// <summary>MEN-4: linked only when Hospital lets this contact's phone through as a guardian whose rights hold; at most <see cref="ContactDependent.Max"/>.</summary>
    public async Task<ContactDependent> Link(Contact contact, Guid patientId, CurrentUser user, CancellationToken ct = default)
    {
        CommercialService.RequireOperator(user);
        using var lease = await locks.Lock(contact.Id, ct); await db.Entry(contact).ReloadAsync(ct);
        if (await db.ContactDependents.SingleOrDefaultAsync(x => x.ContactId == contact.Id && x.PatientId == patientId, ct) is { } existing) return existing;
        if (await db.ContactDependents.CountAsync(x => x.ContactId == contact.Id, ct) >= ContactDependent.Max) throw new ArgumentException($"Este contacto ya tiene {ContactDependent.Max} dependientes.");
        HospitalPatient minor;
        try { minor = await hospital.GetVerifiedPatientAsync(scope.Id, patientId, contact.Phone, ct, allowGuardian: true); }
        catch (HospitalIntegrationException ex) when (ex.Code == "hospital.patient_phone_mismatch") { throw NotGuardian(); }
        if (!minor.VerifiedAsGuardian) throw NotGuardian();
        var row = new ContactDependent { TenantId = scope.Id, ContactId = contact.Id, PatientId = patientId, Source = "staff", LinkedBy = user.Subject };
        db.ContactDependents.Add(row); CrmEndpoints.Audit(db, scope, user, "dependent.linked", contact.Id); await db.SaveChangesAsync(ct);
        return row;
    }
    static HospitalIntegrationException NotGuardian() => new("hospital.not_guardian", HttpStatusCode.Conflict);

    public async Task<bool> Unlink(Contact contact, Guid patientId, CurrentUser user, CancellationToken ct = default)
    {
        CommercialService.RequireOperator(user);
        if (await db.ContactDependents.SingleOrDefaultAsync(x => x.ContactId == contact.Id && x.PatientId == patientId, ct) is not { } row) return false;
        db.ContactDependents.Remove(row); CrmEndpoints.Audit(db, scope, user, "dependent.unlinked", contact.Id); await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>MEN-6: each dependent with the first name, birth date and whether the guardian still acts, as Hospital answers them now.
    /// A record Hospital cannot read stays listed, without those, so the team can still unlink it.</summary>
    public async Task<List<DependentView>> List(Contact contact, CancellationToken ct = default)
    {
        var rows = await db.ContactDependents.AsNoTracking().Where(x => x.ContactId == contact.Id).OrderBy(x => x.LinkedAt).ToListAsync(ct);
        var views = new List<DependentView>();
        foreach (var row in rows)
        {
            HospitalPatient? patient = null;
            try { patient = await hospital.GetPatientForStaffAsync(scope.Id, row.PatientId, ct); }
            catch (Exception ex) when (ex is HospitalIntegrationException or HttpRequestException) { }
            views.Add(new(row.PatientId, patient?.FirstName, patient?.BirthDate, patient?.GuardianRightsApply, row.Source, row.LinkedAt));
        }
        return views;
    }
}
/// <summary>What the CRM shows of a dependent: no family names, no phone, nothing clinical.</summary>
public sealed record DependentView(Guid PatientId, string? FirstName, string? BirthDate, bool? GuardianRightsApply, string Source, DateTimeOffset LinkedAt);
