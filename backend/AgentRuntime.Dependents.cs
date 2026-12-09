using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Recepcion.Integrations;
namespace Recepcion;

/// <summary>MEN-17 (docs/agent-menores.md): the children linked to this contact from the CRM are read only to keep their prescriptions closed.
/// The conversation never offers, chooses or books them: that is the dedicated wave's (D4, agenda de dependientes por WhatsApp).</summary>
public sealed partial class AgentRuntime
{
    List<string>? linkedNames; bool unnamed;
    /// <summary>The first names of the children Hospital still lets this phone act for (MEN-2). Hospital is asked only when the contact has any.
    /// One Hospital could not answer for leaves <see cref="unnamed"/> set: its name is unknown, so it could be the one written.</summary>
    async Task<List<string>> LinkedNames(CancellationToken ct)
    {
        if (linkedNames is not null) return linkedNames;
        var found = new List<string>();
        foreach (var id in await db.ContactDependents.AsNoTracking().Where(x => x.ContactId == contact.Id).OrderBy(x => x.LinkedAt).Select(x => x.PatientId).ToListAsync(ct))
            try { if (await hospital.GetVerifiedPatientAsync(scope.Id, id, contact.Phone, ct, allowGuardian: true) is { VerifiedAsGuardian: true } child) found.Add(child.FirstName); }
            catch (HospitalIntegrationException ex) when (ex.Code == "hospital.patient_phone_mismatch") { } // no longer this phone's to act for
            catch (Exception ex) when (ex is HospitalIntegrationException or HttpRequestException or JsonException) { unnamed = true; }
        return linkedNames = found;
    }

    /// <summary>MEN-17: the last messages name a linked child by first name («la receta de Luis»), not only as «mi hijo». Fails closed.</summary>
    async Task<bool> NamesADependent(CancellationToken ct)
    {
        if (!await db.ContactDependents.AnyAsync(x => x.ContactId == contact.Id, ct)) return false;
        var names = await LinkedNames(ct);
        return unnamed || names.Any(name => System.Text.RegularExpressions.Regex.IsMatch(ActivityFeed.SearchText(heard), $@"\b{System.Text.RegularExpressions.Regex.Escape(ActivityFeed.SearchText(name))}\b"));
    }
}
